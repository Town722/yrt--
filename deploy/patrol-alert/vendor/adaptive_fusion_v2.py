"""三链路短报文调度 v2：把"多路径冗余"收敛成三条可解释的规则。

设计参照（都是现成的工程做法，不自己发明）：
- IEEE 802.1CB（FRER）：同一帧在多条路径复制、接收端按序号消除重复。本文件的三路同序号、只采纳更新，就是它的简化版。
- ITU-T G.8031（1+1/1:1 保护倒换）：故障快速倒换 + 等待恢复计时器（WTR），防止在临界点来回抖。
- RFC 6298：用 SRTT（指数加权往返）估超时，而不是写死一个 450 ms。
- MPTCP / MP-QUIC 的冗余模式：路径按质量排序，冗余是预算，不是常态。

和 v1 的差别只有四条，都是"减法"：
1. 打分改成两个连续的 EWMA（按期率、SRTT），不再用"12 个样本的 p95"（那个窗口里 p95 恒等于最大值）。
2. 迟到确认算"到了但慢"，不再当丢包；只有真超时才记丢。
3. 反馈断了只扩大发送，不清空各链路历史，也不把这几帧判成丢包。
4. 备路按"主路丢时它能不能补上"（条件丢包率）选，只在需要第二份时算，不再要求三路都健康。

对外接口与 v1 完全一致：Scheduler(run, links, policy)、.feedback(...)、.choose(...)、LatestReceiver。
"""
from collections import deque
from dataclasses import dataclass
import math

LINKS = ('wifi', '4g', 'lora')
END = 0xffffffff
PRIOR_LOSS = 0.5          # 没有样本时按最不确定估计，避免开局就把某条路捧成主路
ALPHA = 0.3               # EWMA 系数：约 4 个样本后以实测为主

# 下面三个是工程初值，不是从某批日志拟合出来的；现场按"可接受多久抖一次"再调。
RELIABLE_MARGIN = .20     # 选备路时，可靠性和第一名差超过这个值就不考虑（避免用一条明显更差的路）
KEEP_MARGIN = .15         # 备路互补性差距在这个范围内就保持原备路，不来回换
BACKUP_HOLD = 5           # 备路至少锁这么多周期再重新评估


def percentile(values, fraction):
    return sorted(values)[math.ceil(len(values) * fraction) - 1] if values else None


@dataclass(frozen=True)
class Policy:
    period: float = 1.0
    ack_timeout: float = 0.45     # 兜底超时；实际用 max(ack_timeout, 2.5*SRTT)
    window: int = 12
    probe_every: int = 4
    hold: int = 5                 # 恢复后保持冗余的周期数（WTR）
    recover: int = 4              # 连续确认多少次才重新判为可用
    threshold: float = 0.9        # 兼容 v1 字段，v2 用 loss<=1-threshold
    max_copies: int = 3
    min_copies: int = 2

    def __post_init__(self):
        if not (0 < self.period < math.inf and 0 < self.ack_timeout < math.inf):
            raise ValueError('Invalid period or confirmation timeout')
        if not 1 <= self.min_copies <= self.max_copies <= 3:
            raise ValueError('Invalid redundancy budget')


class Path:
    """一条链路的可用性状态机：UP / SUSPECT / DOWN，外加 WTR。"""

    def __init__(self, name, policy):
        self.name = name
        self.policy = policy
        self.loss = PRIOR_LOSS
        self.timely = 0.6                  # 按期到达率的 EWMA，排序主依据
        self.srtt = None
        self.ok_streak = 0
        self.fail_streak = 0
        self.up = False
        self.wtr_until = -math.inf
        self.last_tx = -math.inf
        self.sent = 0
        self.delivered = 0
        self.local_errors = 0
        self._history = {}                 # seq -> 是否送达，用于算条件丢包
        self._order = deque()
        self._limit = max(policy.window, 48)   # 相关性估计比滑动窗口要长一些才稳

    # ------------------------------------------------------------------ 观测
    def observe(self, seq, outcome, delay, now):
        if outcome == 'unknown':           # 反馈断过，这一帧的结论不可信，整条丢掉
            return
        self._history[seq] = outcome in ('ok', 'late')
        self._order.append(seq)
        while len(self._order) > self._limit:
            self._history.pop(self._order.popleft(), None)
        if outcome in ('ok', 'late'):
            self.delivered += 1
            self.loss = (1 - ALPHA) * self.loss
            self.timely = (1 - ALPHA) * self.timely + ALPHA * (1.0 if outcome == 'ok' else 0.0)
            self.ok_streak += 1
            self.fail_streak = 0
            if delay is not None:
                self.srtt = delay if self.srtt is None else (1 - ALPHA) * self.srtt + ALPHA * delay
            if (self.ok_streak >= self.policy.recover and now >= self.wtr_until
                    and self.timely >= 0.7):
                self.up = True
            return
        self.loss = (1 - ALPHA) * self.loss + ALPHA
        self.timely = (1 - ALPHA) * self.timely
        self.fail_streak += 1
        self.ok_streak = 0
        if outcome == 'local':
            self.local_errors += 1
        if self.fail_streak >= 2:
            if self.up:
                self.wtr_until = now + self.policy.hold * self.policy.period
            self.up = False

    def delivered_rate(self):
        return 1.0 - self.loss

    def tier(self):
        if self.up:
            return 0
        return 1 if self.timely >= 0.5 else 2

    def usable(self):
        return self.tier() <= 1

    def rank(self):
        # 先比"按期到"的分档（0.05 一档，避免 0.003 这种噪声压过 3 倍时延差），再比 SRTT
        bucket = -round(self.timely * 20) / 20
        return (self.tier(), bucket, self.srtt if self.srtt is not None else 9.9,
                LINKS.index(self.name))

    def state(self):
        return {0: 'good', 1: 'learning', 2: 'bad'}[self.tier()]


class Scheduler:
    """所有时间都是发送端单调时钟的秒。一个实例只服务一次 run。"""

    def __init__(self, run, links=LINKS, policy=None):
        self.run = run
        self.p = policy or Policy()
        self.links = tuple(l for l in LINKS if l in links and
                           (l != 'lora' or self.p.period >= .5))
        if not self.links:
            raise ValueError('No eligible short-message link')
        self.paths = {l: Path(l, self.p) for l in self.links}
        self.pending = {}
        self.active = tuple(self.links[:min(2, self.p.max_copies)])
        self.last_feedback = -math.inf
        self.last_seq = 0
        self.last_time = -math.inf
        self.copies = 0
        self.switches = 0
        self.backup = None
        self._backup_at = -math.inf
        self._last_active = self.active

    # ------------------------------------------------------------- 时间预算
    def _rto(self, link):
        p = self.paths[link]
        base = self.p.ack_timeout
        if p.srtt is not None:
            base = max(base, 2.5 * p.srtt)
        return min(base, 2.0)

    def _grace(self):
        return .5 * self.p.period

    def _stale(self, now):
        return now - self.last_feedback > 2 * self.p.period + self.p.ack_timeout

    # ------------------------------------------------------------------ 反馈
    def feedback(self, run, seq, link, now, failed=False, timely=True):
        item = self.pending.get((seq, link))
        if run != self.run or item is None or item[1] is not None:
            return False
        age = now - item[0]
        limit = self._rto(link) + self._grace()
        if failed:
            item[1] = ('local', age)
        elif 0 <= age <= limit:
            item[1] = ('ok' if timely else 'late', age)
        else:
            return False
        if not failed:
            self.last_feedback = max(self.last_feedback, now)
        return True

    # ------------------------------------------------------------------ 决策
    def _settle(self, now):
        stale = self._stale(now)
        for key, item in list(self.pending.items()):
            sent, result = item
            if result is not None:
                outcome, delay = result
            else:
                if now - sent < self._rto(key[1]) + self._grace():
                    continue
                if stale:
                    outcome, delay = 'unknown', None
                else:
                    outcome, delay = 'lost', None
            self.paths[key[1]].observe(key[0], outcome, delay, sent)
            del self.pending[key]

    def _complement(self, primary, candidates, need=None):
        """算出"主路漏的序号，备路能补上的比例"：越高越该当第二份。

        只在共同观测过的序号上比较，样本不够就按原排名，不乱猜。
        """
        hist = self.paths[primary]._history
        need = need or max(4, self.p.window // 3)
        failed = [s for s, ok in hist.items() if not ok]
        if len(failed) < need:
            return {}
        scores = {}
        for link in candidates:
            h = self.paths[link]._history
            common = [s for s in failed if s in h]
            scores[link] = (sum(1 for s in common if not h[s]) / len(common)
                            if len(common) >= need else 1.0)
        return scores

    def choose(self, seq, now):
        if not (self.last_seq < seq < END and math.isfinite(now) and now >= self.last_time):
            raise ValueError('Expected increasing sequence and monotonic sender time')
        self.last_seq, self.last_time = seq, now
        p = self.p
        self._settle(now)

        eligible = [l for l in self.links
                    if l != 'lora' or now - self.paths[l].last_tx >= max(.5, p.period)]
        ranked = sorted(eligible, key=lambda l: self.paths[l].rank())
        stale = self._stale(now)
        usable = [l for l in ranked if self.paths[l].usable()]

        need = 1 if p.min_copies == 1 else 2
        if stale or len(usable) < min(need, len(self.links)):
            count = p.max_copies
            reason = 'feedback_unknown' if stale else 'learning'
        elif p.min_copies == 1:
            count = 1
            reason = 'solo'
        else:
            count = p.min_copies
            reason = 'stable'

        # 非回切：当前主路只要没明显变差就继续用，避免两条同样差的链路来回抢
        primary = ranked[0]
        if self.active:
            current = self.active[0]
            if (current in ranked
                    and self.paths[current].tier() <= self.paths[primary].tier()
                    and self.paths[current].timely >= self.paths[primary].timely - 0.05):
                primary = current
        rest = [l for l in ranked if l != primary]
        # 第二份按"互补性"选：主路丢的序号，谁能补上；差距不大就保持原备路，避免来回换
        if count >= 2 and rest:
            # 先在"可靠性和第一名差不多"的候选里挑，避免为了互补去用一条明显更差的路
            top = max(self.paths[l].timely for l in rest)
            pool = [l for l in rest
                    if self.paths[l].timely >= top - RELIABLE_MARGIN] or rest
            if self.backup in pool and now - self._backup_at < BACKUP_HOLD * p.period:
                best = self.backup
            else:
                scores = self._complement(primary, pool)
                if scores:
                    best = min(pool, key=lambda l: (scores.get(l, 1.0), self.paths[l].rank()))
                    if (self.backup in pool and self.backup in scores
                            and scores[self.backup] <= scores[best] + KEEP_MARGIN):
                        best = self.backup
                else:
                    best = min(pool, key=lambda l: self.paths[l].rank())
                self._backup_at = now
            self.backup = best
            rest = [best] + [l for l in rest if l != best]
        selected = [primary] + rest[:max(0, count - 1)]

        # 空闲链路低频探测，刷新它的历史（不额外占副本预算）
        if len(selected) < p.max_copies:
            idle = [l for l in ranked if l not in selected and
                    now - self.paths[l].last_tx >= p.probe_every * p.period]
            if idle:
                selected.append(min(idle, key=lambda l: self.paths[l].last_tx))

        for link in selected:
            self.pending[seq, link] = [now, None]
            path = self.paths[link]
            path.last_tx = now
            path.sent += 1
        self.copies += len(selected)

        active = tuple(selected[:count])
        if set(active) != set(self._last_active):
            self.switches += 1
            self._last_active = active
        self.active = active

        return dict(seq=seq, links=selected, active=list(active), reason=reason,
                    stale=stale, copies=len(selected), switches=self.switches,
                    loss={l: round(q.loss, 3) for l, q in self.paths.items()},
                    srtt_ms={l: (round(1000 * q.srtt, 1) if q.srtt is not None else None)
                             for l, q in self.paths.items()},
                    status={l: q.state() for l, q in self.paths.items()},
                    confirmed_rate={l: round(q.timely, 3) for l, q in self.paths.items()},
                    delivered_rate={l: round(q.delivered_rate(), 3) for l, q in self.paths.items()})


class LatestReceiver:
    """调用方负责会话、完整性和期限；这里只做"只采纳更新且未过期"。"""

    def __init__(self, run):
        self.run = run
        self.top = 0
        self.last_update = None
        self.stats = {'adopted': 0, 'late': 0, 'duplicate': 0, 'expired': 0, 'invalid': 0}

    def accept(self, run, seq, now, deadline):
        if run != self.run or not 0 < seq < END:
            self.stats['invalid'] += 1
            return 'invalid'
        if not now <= deadline:
            self.stats['expired'] += 1
            return 'expired'
        if seq <= self.top:
            result = 'duplicate' if seq == self.top else 'late'
            self.stats[result] += 1
            return result
        self.top, self.last_update = seq, now
        self.stats['adopted'] += 1
        return 'adopted'
