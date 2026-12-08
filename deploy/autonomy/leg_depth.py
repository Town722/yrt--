"""Measure leg and nearer foreground depths from a calibrated RGB-D pair."""

import cv2
import numpy as np


def measure_depth(depth_mm, leg_masks, foreground_roi, arrival_gap_ms):
    """Use RGB-aligned depth in mm and a caller-defined foreground region.

    Return per-leg depths and the nearest supported foreground region.
    Missing depths are None. Distances are optical-axis depths.
    """
    unknown = ([None] * len(leg_masks), None)
    if (depth_mm is None or depth_mm.ndim != 2 or depth_mm.dtype != np.uint16
            or arrival_gap_ms is None or not 0 <= arrival_gap_ms <= 20):
        return unknown
    if any(mask.shape != depth_mm.shape for mask in leg_masks):
        raise ValueError("Leg masks must match the aligned depth dimensions")
    if foreground_roi.shape != depth_mm.shape:
        raise ValueError("Foreground ROI must match the aligned depth dimensions")

    valid = (depth_mm >= 400) & (depth_mm <= 8000)
    kernel = np.ones((5, 5), dtype=np.uint8)
    distances = []
    excluded = np.zeros(depth_mm.shape, dtype=np.uint8)
    for mask in leg_masks:
        mask = (mask != 0).astype(np.uint8)
        excluded |= cv2.dilate(mask, kernel, iterations=4)
        inner = cv2.erode(mask, kernel) != 0
        samples = depth_mm[inner & valid]
        distance = None
        if samples.size >= max(80, int(inner.sum() * 0.25)):
            lo, median, hi = np.percentile(samples, (15, 50, 85))
            if hi - lo <= max(180, median * 0.15):
                distance = float(median)
        distances.append(distance)

    measured = [distance for distance in distances if distance is not None]
    if not measured:
        return distances, None
    nearest_leg = min(measured)
    margin = max(80, nearest_leg * 0.05)
    closer = valid & (foreground_roi != 0) & (excluded == 0)
    closer &= depth_mm < nearest_leg - margin
    count, labels, stats, _ = cv2.connectedComponentsWithStats(
        closer.astype(np.uint8), connectivity=8)
    candidates = [
        (float(np.median(depth_mm[labels == index])),
         tuple(int(value) for value in stats[index, :4]))
        for index in range(1, count)
        if stats[index, cv2.CC_STAT_AREA] >= 80
    ]
    return distances, min(candidates, key=lambda candidate: candidate[0]) if candidates else None
