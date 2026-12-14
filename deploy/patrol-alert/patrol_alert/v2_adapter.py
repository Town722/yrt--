"""v2 适配层：只借观测模型，不借它的周期发送决策。

加载顺序：
1. 环境变量 `PATROL_V2_PATH` 指向的文件（现场跟随更新版）；
2. 仓库内 `deploy/three-link/adaptive_fusion_v2.py`（若已提交）；
3. 本模块 `vendor/adaptive_fusion_v2.py`（原样副本，见 vendor/PROVENANCE.md）。

复用的是 `Path` 里的两枚 EWMA（按期率、丢失率）、SRTT、UP/DOWN + WTR 状态机；
`Scheduler` 不参与，因为告警是事件驱动、要按版本确认，和"每秒一帧的心跳"不是一类业务。
"""
from __future__ import annotations

import hashlib
import importlib.util
import os
import sys

_HERE = os.path.dirname(os.path.abspath(__file__))
_DEFAULT = os.path.normpath(os.path.join(_HERE, '..', 'vendor', 'adaptive_fusion_v2.py'))
_REPO = os.path.normpath(os.path.join(_HERE, '..', '..', 'three-link', 'adaptive_fusion_v2.py'))


def _load(path):
    spec = importlib.util.spec_from_file_location('patrol_alert._v2_reference', path)
    module = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = module
    spec.loader.exec_module(module)
    return module


def load():
    candidates = [os.environ.get('PATROL_V2_PATH'), _REPO, _DEFAULT]
    for path in candidates:
        if path and os.path.isfile(path):
            return _load(path), path
    raise ImportError('找不到 adaptive_fusion_v2.py：请设置 PATROL_V2_PATH，'
                      '或保留 vendor 副本。')


V2, V2_PATH = load()
V2_SHA256 = hashlib.sha256(open(V2_PATH, 'rb').read()).hexdigest().upper()


def new_path(name, *, period_s=1.0, ack_rto_s=2.0, recover_ok=4, hold_cycles=5):
    """构造一条 v2 路径状态机。参数口径见 config.LinkPolicy。"""
    policy = V2.Policy(period=period_s, ack_timeout=ack_rto_s,
                       recover=recover_ok, hold=hold_cycles)
    return V2.Path(name, policy)


def provenance():
    return dict(path=V2_PATH, sha256=V2_SHA256, module=getattr(V2, '__name__', 'adaptive_fusion_v2'))