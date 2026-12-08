#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
densepose_to_yolo_seg.py
DensePose-COCO (dp_masks, 14 部件 / 256x256 RLE) -> YOLO 实例分割标签

设计目标（对应低速小车低机位小腿分割）：
  1. 只取 DensePose 的 Lower Leg Right(7) / Lower Leg Left(8)，合并成同一个类 lower_leg，
     但左右两条腿各保留为独立实例。
  2. 上边界=大腿(Upper Leg 5/6)自然切分，下边界=脚(Foot 3/4)自然切分，因此膝盖/踝关节
     附近不需要额外关键点，鞋不会被并进小腿。
  3. 所有裁剪增强在“按原始图片划分”之后生成，父图属于 train 的裁剪样本只会进 train。
  4. 关键：拒绝会把“未标注的人的小腿”带进画面的裁剪窗口，避免把真实小腿学成背景。

输出 YOLO 分割目录：
  <out>/images/{train,val}/*.jpg
  <out>/labels/{train,val}/*.txt      # 每行: cls x1 y1 x2 y2 ... (归一化多边形)
  <out>/dataset.yaml
  <out>/stats.json

依赖: numpy, opencv-python, pycocotools
本脚本在真实 DensePose 文件上尚未跑通验证（本机无 20GB 数据），字段映射已按官方
data_format.md 对齐；首次运行请务必加 --limit 50 --save-vis 20 做目视抽查。

示例:
  python densepose_to_yolo_seg.py \
    --ann-train D:/dp/annotations/densepose_train2014.json \
    --ann-val   D:/dp/annotations/densepose_minival2014.json \
    --images-train D:/coco/train2014 \
    --images-val   D:/coco/val2014 \
    --out D:/lower_leg/dataset \
    --link hardlink \
    --crop-prob 0.35 --max-crops-per-image 3 \
    --limit 0
"""

import argparse
import json
import os
import random
import sys
from collections import Counter, defaultdict

import cv2
import numpy as np

try:
    from pycocotools import mask as maskUtils
except ImportError:
    sys.exit("需要 pycocotools: pip install pycocotools")

# ---------------------------------------------------------------- 常量
DP_SIZE = 256
# data_format.md 顺序（0-based）：
# 0 Torso, 1 RHand, 2 LHand, 3 LFoot, 4 RFoot, 5 UpperLegR, 6 UpperLegL,
# 7 LowerLegR, 8 LowerLegL, 9 UpperArmL, 10 UpperArmR, 11 LowerArmL, 12 LowerArmR, 13 Head
DP_LOWER_LEG = (7, 8)
DP_UPPER_LEG = (5, 6)
DP_FOOT = (3, 4)


# ---------------------------------------------------------------- RLE 工具
def _counts(c):
    if isinstance(c, list):
        return c
    if isinstance(c, bytes):
        return c
    return c.encode("ascii")


def decode_dp_rle(entry):
    """dp_masks 的一个元素 -> 256x256 uint8 (0/1)"""
    if not entry:
        return None
    if isinstance(entry, dict):
        size = entry.get("size", [DP_SIZE, DP_SIZE])
        counts = entry.get("counts", None)
        if counts is None:
            return None
        rle = {"size": [int(size[0]), int(size[1])], "counts": _counts(counts)}
    else:
        rle = {"size": [DP_SIZE, DP_SIZE], "counts": _counts(entry)}
    try:
        m = maskUtils.decode(rle)
    except Exception:
        # 少见: counts 是未压缩的 list
        m = maskUtils.decode(maskUtils.frPyObjects(rle, rle["size"][0], rle["size"][1]))
    if m.ndim == 3:
        m = m[:, :, 0]
    return (m > 0).astype(np.uint8)


def paste_part(m256, bbox, W, H):
    """把 256x256 的部件掩膜按 bbox 放大贴回原图坐标"""
    x, y, w, h = bbox
    x0 = int(np.floor(x))
    y0 = int(np.floor(y))
    w = max(1, int(np.ceil(w)))
    h = max(1, int(np.ceil(h)))
    # 允许 1px 溢出后裁掉
    x1, y1 = min(W, x0 + w), min(H, y0 + h)
    if x0 >= W or y0 >= H or x1 <= 0 or y1 <= 0:
        return None
    big = cv2.resize(m256, (w, h), interpolation=cv2.INTER_LINEAR)
    big = (big > 0.5).astype(np.uint8)
    canvas = np.zeros((H, W), np.uint8)
    sx0, sy0 = max(0, x0), max(0, y0)
    canvas[sy0:y1, sx0:x1] = big[sy0 - y0:y1 - y0, sx0 - x0:x1 - x0]
    return canvas


# ---------------------------------------------------------------- 多边形
def mask_to_poly(mask, eps_ratio=0.010, min_area=16.0, keep_all_components=False):
    """二值 mask -> 归一化前的整数多边形列表（按面积降序）"""
    if mask is None or mask.max() == 0:
        return []
    cnts, _ = cv2.findContours(mask.astype(np.uint8), cv2.RETR_EXTERNAL,
                               cv2.CHAIN_APPROX_SIMPLE)
    items = []
    for c in cnts:
        a = cv2.contourArea(c)
        if a < min_area:
            continue
        eps = max(1.5, eps_ratio * cv2.arcLength(c, True))
        ap = cv2.approxPolyDP(c, eps, True)
        if ap is None or len(ap) < 3:
            continue
        items.append((a, ap.reshape(-1, 2).astype(np.float32)))
    items.sort(key=lambda t: -t[0])
    if not keep_all_components:
        items = items[:1]  # YOLO 一行一个多边形；遮挡断成两块时保留主块
    return [p for _, p in items]


def norm_poly(poly, W, H):
    p = poly.copy()
    p[:, 0] = np.clip(p[:, 0] / float(W), 0.0, 1.0)
    p[:, 1] = np.clip(p[:, 1] / float(H), 0.0, 1.0)
    return p


def poly_area_px(poly):
    return float(abs(cv2.contourArea(poly.astype(np.float32))))


# ---------------------------------------------------------------- 数据组织
class Sample(object):
    __slots__ = ("img_path", "file_name", "W", "H", "instances", "annotations", "crowd_boxes",
                 "undp_person_boxes", "src_id")

    def __init__(self):
        self.instances = []  # list of dict(cls, mask, bbox)
        self.annotations = []


def build_index(ann_path, images_root):
    """读一个 DensePose json，返回 {image_id: Sample} 与统计"""
    print("[read] %s" % ann_path)
    with open(ann_path, "r") as f:
        d = json.load(f)
    imgs = {im["id"]: im for im in d["images"]}
    samples = {}
    for im in d["images"]:
        s = Sample()
        s.file_name = im["file_name"]
        s.img_path = os.path.join(images_root, im["file_name"])
        s.W, s.H = int(im["width"]), int(im["height"])
        s.src_id = im["id"]
        s.crowd_boxes = []
        s.undp_person_boxes = []
        samples[im["id"]] = s

    n_dp_person = 0
    n_person = 0
    missing_file = 0
    for ann in d["annotations"]:
        s = samples.get(ann["image_id"])
        if s is None:
            continue
        if not os.path.exists(s.img_path):
            missing_file += 1
        iscrowd = int(ann.get("iscrowd", 0))
        bbox = ann.get("bbox", None)
        if iscrowd:
            if bbox:
                s.crowd_boxes.append(bbox)
            continue
        n_person += 1
        dp = ann.get("dp_masks", None)
        has_dp = bool(dp) and len(dp) >= 14
        if not has_dp:
            if bbox:
                s.undp_person_boxes.append(bbox)
            continue
        n_dp_person += 1
        if bbox and bbox[2] > 0 and bbox[3] > 0:
            s.annotations.append(ann)

    print("  images=%d  person_ann=%d  with_dp_masks=%d  missing_img_ann=%d"
          % (len(samples), n_person, n_dp_person, missing_file))
    return samples


def load_instances(s, with_person):
    for ann in s.annotations:
        bbox = ann["bbox"]
        dp = ann["dp_masks"]
        # 0) person 类：用 COCO 自己的实例分割
        if with_person:
            seg = ann.get("segmentation", None)
            pmask = None
            if isinstance(seg, list) and len(seg) > 0:
                rles = maskUtils.frPyObjects(seg, s.H, s.W)
                pmask = maskUtils.decode(rles)
                if pmask.ndim == 3:
                    pmask = pmask.max(axis=2)
                pmask = (pmask > 0).astype(np.uint8)
            elif isinstance(seg, dict):
                pmask = maskUtils.decode(
                    {"size": seg["size"], "counts": _counts(seg["counts"])}
                )
                if pmask.ndim == 3:
                    pmask = pmask.max(axis=2)
                pmask = (pmask > 0).astype(np.uint8)
            if pmask is not None and pmask.max() > 0:
                s.instances.append({"cls": 0, "mask": pmask, "bbox": bbox})

        # 1) lower_leg：左右各一个实例
        for pid in DP_LOWER_LEG:
            m256 = decode_dp_rle(dp[pid])
            if m256 is None or m256.max() == 0:
                continue
            full = paste_part(m256, bbox, s.W, s.H)
            if full is None or full.max() == 0:
                continue
            s.instances.append({"cls": 1, "mask": full, "bbox": bbox})


# ---------------------------------------------------------------- 输出
def emit_full(sample, label_path, min_area, with_person):
    lines = []
    for ins in sample.instances:
        if ins["cls"] == 0 and not with_person:
            continue
        if ins["cls"] == 1 and int(ins["mask"].sum()) < min_area:
            continue
        for poly in mask_to_poly(ins["mask"], min_area=min_area):
            if poly_area_px(poly) < min_area:
                continue
            p = norm_poly(poly, sample.W, sample.H)
            lines.append("%d " % (ins["cls"] if with_person else 0) +
                         " ".join("%.5f %.5f" % (a, b) for a, b in p))
    with open(label_path, "w") as f:
        f.write("\n".join(lines) + ("\n" if lines else ""))
    return len(lines)


def crop_box_for_leg(leg_mask, W, H, rng, h_frac_lo=0.45, h_frac_hi=0.95):
    ys, xs = np.where(leg_mask > 0)
    if len(ys) == 0:
        return None
    x0, x1 = xs.min(), xs.max()
    y0, y1 = ys.min(), ys.max()
    lh = max(2, y1 - y0)
    lw = max(2, x1 - x0)
    target_h = lh / rng.uniform(h_frac_lo, h_frac_hi)
    aspect = rng.uniform(0.75, 1.8)  # w/h
    ch = int(round(target_h))
    cw = int(round(ch * aspect))
    cx = int(round((x0 + x1) / 2.0 + rng.uniform(-0.35, 0.35) * lw))
    cy = int(round((y0 + y1) / 2.0 + rng.uniform(-0.25, 0.25) * lh))
    xa = max(0, min(W - cw, cx - cw // 2))
    ya = max(0, min(H - ch, cy - ch // 2))
    cw = min(cw, W - xa)
    ch = min(ch, H - ya)
    if cw < 64 or ch < 64:
        return None
    return [xa, ya, cw, ch]


def box_overlap_ratio(box, rect):
    ax, ay, aw, ah = box
    bx, by, bw, bh = rect
    x0 = max(ax, bx)
    y0 = max(ay, by)
    x1 = min(ax + aw, bx + bw)
    y1 = min(ay + ah, by + bh)
    if x1 <= x0 or y1 <= y0:
        return 0.0
    return ((x1 - x0) * (y1 - y0)) / float(bw * bh)


def emit_crop(sample, rect, img, out_img, out_lbl, min_area, min_keep_ratio, with_person):
    xa, ya, cw, ch = rect
    crop = img[ya:ya + ch, xa:xa + cw]
    lines = []
    kept = 0
    for ins in sample.instances:
        if ins["cls"] == 0 and not with_person:
            continue
        full = ins["mask"]
        sub = full[ya:ya + ch, xa:xa + cw]
        a_sub = int(sub.sum())
        a_full = int(full.sum())
        if a_full == 0 or a_sub == 0:
            continue
        if ins["cls"] == 1:
            if a_sub < min_area or a_sub / float(a_full) < min_keep_ratio:
                continue
            kept += 1
        for poly in mask_to_poly(sub, min_area=min_area):
            if poly_area_px(poly) < min_area:
                continue
            p = norm_poly(poly, cw, ch)
            lines.append("%d " % (ins["cls"] if with_person else 0) +
                         " ".join("%.5f %.5f" % (a, b) for a, b in p))
    if kept == 0:
        return 0, 0
    cv2.imwrite(out_img, crop, [int(cv2.IMWRITE_JPEG_QUALITY), 92])
    with open(out_lbl, "w") as f:
        f.write("\n".join(lines) + ("\n" if lines else ""))
    return kept, len(lines)


# ---------------------------------------------------------------- 主流程
def ensure(p):
    if not os.path.isdir(p):
        os.makedirs(p)


def place(src, dst, mode):
    if mode == "none":
        return
    if os.path.exists(dst):
        return
    if mode == "hardlink":
        try:
            os.link(src, dst)
            return
        except Exception:
            pass
    try:
        os.symlink(src, dst)
    except Exception:
        import shutil
        shutil.copy2(src, dst)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--ann-train", required=True)
    ap.add_argument("--ann-val", default="")
    ap.add_argument("--images-train", required=True)
    ap.add_argument("--images-val", default="")
    ap.add_argument("--out", required=True)
    ap.add_argument("--link", default="hardlink", choices=["hardlink", "symlink", "copy", "none"])
    ap.add_argument("--no-person", action="store_true", help="只训 lower_leg 单类")
    ap.add_argument("--min-leg-px", type=int, default=48, help="小腿实例最小像素面积")
    ap.add_argument("--min-keep-ratio", type=float, default=0.20,
                    help="裁剪后小腿保留比例下限，低于则丢弃该裁剪")
    ap.add_argument("--crop-prob", type=float, default=0.0, help="每条小腿生成裁剪样本的概率")
    ap.add_argument("--max-crops-per-image", type=int, default=3)
    ap.add_argument("--undp-overlap-reject", type=float, default=0.02,
                    help="裁剪窗口与'无 dp 标注的人'的框重叠比例上限")
    ap.add_argument("--drop-undp-large", type=float, default=0.30,
                    help="整图过滤：无 dp 标注的人框高 > 该比例(×图高) 就丢弃整张图；0=不启用")
    ap.add_argument("--val-ratio", type=float, default=0.05, help="未给 ann-val 时按图片划分")
    ap.add_argument("--seed", type=int, default=0)
    ap.add_argument("--limit", type=int, default=0, help="只处理前 N 张，用于冒烟测试")
    ap.add_argument("--save-vis", type=int, default=0, help="保存 N 张叠加可视化")
    args = ap.parse_args()

    rng = random.Random(args.seed)
    with_person = not args.no_person

    train = build_index(args.ann_train, args.images_train)
    val = {}
    if args.ann_val:
        val = build_index(args.ann_val, args.images_val or args.images_train)
    else:
        ids = sorted(iid for iid, sample in train.items() if os.path.isfile(sample.img_path))
        rng.shuffle(ids)
        k = int(len(ids) * args.val_ratio)
        val = {i: train.pop(i) for i in ids[:k]}
        # 保证 val 用同一图片根目录
    if args.limit:
        train = dict((iid, sample) for iid, sample in sorted(train.items())
                     if os.path.isfile(sample.img_path))
        train = dict(list(train.items())[:args.limit])

    root = args.out
    for sp in ("train", "val"):
        ensure(os.path.join(root, "images", sp))
        ensure(os.path.join(root, "labels", sp))

    stats = {"splits": {}, "crops": 0, "rejected_crop_undp": 0, "rejected_crop_keep": 0}
    vis_left = args.save_vis

    for split, samples in (("train", train), ("val", val)):
        n_img = 0
        n_ln = 0
        n_person = 0
        n_leg = 0
        c = Counter()
        for iid in sorted(samples.keys()):
            s = samples[iid]
            if not os.path.exists(s.img_path):
                c["missing_img"] += 1
                continue
            # 整图过滤：画面里有“大块但没标小腿”的人，会把真实小腿教成背景
            if (args.drop_undp_large > 0 and
                    any(b[3] > args.drop_undp_large * s.H
                        for b in s.undp_person_boxes + s.crowd_boxes)):
                c["drop_undp_large"] += 1
                continue
            img = cv2.imread(s.img_path)
            if img is None:
                c["read_fail"] += 1
                continue
            load_instances(s, with_person)
            base = "%s_%d" % (split, iid)
            dst_img = os.path.join(root, "images", split, base + ".jpg")
            dst_lbl = os.path.join(root, "labels", split, base + ".txt")
            place(s.img_path, dst_img, args.link)
            n = emit_full(s, dst_lbl, args.min_leg_px, with_person)
            n_img += 1
            n_ln += n
            for ins in s.instances:
                if ins["cls"] == 0:
                    n_person += 1
                elif int(ins["mask"].sum()) >= args.min_leg_px:
                    n_leg += 1

            # 可视化抽查
            if vis_left > 0:
                vis = img.copy()
                for ins in s.instances:
                    col = (0, 255, 0) if ins["cls"] == 0 else (0, 0, 255)
                    vis[ins["mask"] > 0] = (0.55 * vis[ins["mask"] > 0] + 0.45 * np.array(col)).astype(np.uint8)
                cv2.imwrite(os.path.join(root, "vis_%s_%d.jpg" % (split, iid)), vis)
                vis_left -= 1

            # 裁剪增强（只在 train）
            if split != "train" or args.crop_prob <= 0:
                s.instances.clear()
                continue
            legs = [ins for ins in s.instances
                    if ins["cls"] == 1 and int(ins["mask"].sum()) >= args.min_leg_px]
            if not legs:
                s.instances.clear()
                continue
            rng.shuffle(legs)
            made = 0
            for li, leg in enumerate(legs):
                if made >= args.max_crops_per_image:
                    break
                if rng.random() > args.crop_prob:
                    continue
                rect = crop_box_for_leg(leg["mask"], s.W, s.H, rng)
                if rect is None:
                    continue
                # 关键过滤：窗口里不能带入“未标注 dp 的人”
                bad = False
                for box in s.undp_person_boxes:
                    if box_overlap_ratio(box, rect) > args.undp_overlap_reject:
                        bad = True
                        break
                if not bad:
                    for box in s.crowd_boxes:
                        if box_overlap_ratio(box, rect) > args.undp_overlap_reject:
                            bad = True
                            break
                if bad:
                    stats["rejected_crop_undp"] += 1
                    continue
                ci = "%s_%d_c%d" % (split, iid, li)
                kept, nl = emit_crop(
                    s, rect, img,
                    os.path.join(root, "images", split, ci + ".jpg"),
                    os.path.join(root, "labels", split, ci + ".txt"),
                    args.min_leg_px, args.min_keep_ratio, with_person)
                if kept == 0:
                    stats["rejected_crop_keep"] += 1
                    continue
                stats["crops"] += 1
                made += 1
            s.instances.clear()

        stats["splits"][split] = {
            "images": n_img, "label_lines": n_ln,
            "person_instances": n_person, "lower_leg_instances": n_leg,
            "skipped": dict(c),
        }
        print("[done] %s images=%d legs=%d lines=%d" % (split, n_img, n_leg, n_ln))

    names = {0: "person", 1: "lower_leg"} if with_person else {0: "lower_leg"}
    yml = []
    yml.append("path: %s" % root.replace("\\", "/"))
    yml.append("train: images/train")
    yml.append("val: images/val")
    yml.append("names:")
    for k in sorted(names):
        yml.append("  %d: %s" % (k, names[k]))
    with open(os.path.join(root, "dataset.yaml"), "w") as f:
        f.write("\n".join(yml) + "\n")

    with open(os.path.join(root, "stats.json"), "w") as f:
        json.dump(stats, f, indent=2, ensure_ascii=False)
    print(json.dumps(stats, indent=2, ensure_ascii=False))


if __name__ == "__main__":
    main()
