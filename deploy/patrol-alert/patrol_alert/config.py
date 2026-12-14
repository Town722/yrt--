"""集中配置：所有阈值、预算、单位与依据都写在这里。

约定：
- 时间单位一律秒（字段名带 `_s`），字节单位一律字节（`_bytes`），速率用 bit/s 时带 `_bps`。
- `source` 只写三类：`v2`（复用 v2 的既有取值）、`measured`（本项目实测）、`engineering`
  （工程初值，现场可改）。凡是"看起来像实测、其实没有测过"的参数，一律标 `simulated`。
- 本模块不按某一次实验的距离或信号强度硬编码任何阈值；链路质量全部来自在线观测。
"""
from dataclasses import asdict, dataclass, field, replace

LINKS = ('wifi', '4g', 'lora')
BROADBAND = ('wifi', '4g')


@dataclass(frozen=True)
class LinkPolicy:
    """短报文链路的观测与滞回参数，直接沿用 v2 的口径。"""

    period_s: float = 1.0          # v2：调度周期；用于 WTR 与陈旧判定
    ack_rto_s: float = 2.0         # v2：`_rto` 的硬上限；本项目用作"未确认"判定
    recover_ok: int = 4            # v2：连续 4 次按期才判 UP
    hold_cycles: int = 5           # v2：恢复后锁 5 个周期（G.8031 WTR）
    feedback_stale_s: float = 3.0  # v2 为 2*period+ack_timeout=2.45 s，这里上取整到 3 s，覆盖 SSH 尾延迟
    late_window_s: float = 5.0     # 超过期限但仍在窗口内到达记"迟到"，超过记"丢失"
    alert_deadline_s: float = 2.0  # 首个持久化确认的目标时限；2 s 与 RTO 同量级
    ewma_alpha: float = 0.3        # v2：约 4 个样本后以实测为主


@dataclass(frozen=True)
class MediaPolicy:
    """媒体降级与吞吐口径。媒体内容全部是分块模拟，不落真实视频。"""

    video_bytes: int = 48 * 1024       # 模拟视频片段大小
    image_bytes: int = 8 * 1024        # 模拟图片大小
    video_min_bps: int = 48 * 1024     # 48 KiB 要在 8 s 内送完 → 49 kbit/s
    image_min_bps: int = 16 * 1024     # 8 KiB 要在 4 s 内送完 → 16 kbit/s
    chunk_bytes: dict = field(default_factory=lambda: {'wifi': 1024, '4g': 900})
    video_chunks: int = 8
    image_chunks: int = 2
    throughput_alpha: float = 0.3
    backlog_cap_bytes: int = 256 * 1024
    fresh_s: float = 12.0              # 吞吐样本超过这个年龄视为"新鲜度不足"
    recover_hold_s: float = 10.0        # 媒体档位回升前的观察时间（迟滞）
    resume_after_alert_s: float = 2.0   # 告警确认后多久恢复媒体


@dataclass(frozen=True)
class LoraPolicy:
    """LoRa 空口预算。9600 8N1 → 每字节 10 bit。"""

    baud: int = 9600
    bits_per_byte: int = 10
    fixed_overhead_s: float = 0.12   # 实测 20 B 中位 141–188 ms，减 UART 20.8 ms 得 120–167 ms，取下界
    min_interval_s: float = 1.0      # 告警限频：1 帧/秒（实验里 2 Hz 已可跑，但遥控是半双工停等）
    window_s: float = 10.0           # 占用率统计窗口
    reserve_ratio: float = 0.5       # 为遥控预留的份额；遥控停等超时 0.35 s/次，属模拟假设
    max_frame_bytes: int = 96        # 单帧上限，留出余量；摘要帧 60 B
    allow_media: bool = False        # 明确禁止在 LoRa 上发媒体
    ack_bytes: int = 39              # ACK 帧长（含 seq 回显），计入占用


@dataclass(frozen=True)
class QueuePolicy:
    ttl_s: float = 600.0             # 未解除告警的最长重试期
    cleared_ttl_s: float = 120.0     # 解除消息较短，过期即不再补
    max_items: int = 256
    max_bytes: int = 2 * 1024 * 1024
    # 指数退避但封顶 2 s：全断时也要靠"继续尝试"才能重新观测到链路恢复，
    # 8 s 的尾巴会让恢复后的首个告警白等一个退避周期。
    retry_backoff_s: tuple = (0.5, 1.0, 2.0, 2.0, 2.0)


@dataclass(frozen=True)
class GeoPolicy:
    """定位只描述车辆，不冒充火源。"""

    lat_scale: int = 10_000_000
    bearing_scale: int = 100
    invalid_lat: int = -(2 ** 31)
    invalid_bearing: int = 0xFFFF


@dataclass(frozen=True)
class Policy:
    link: LinkPolicy = field(default_factory=LinkPolicy)
    media: MediaPolicy = field(default_factory=MediaPolicy)
    lora: LoraPolicy = field(default_factory=LoraPolicy)
    queue: QueuePolicy = field(default_factory=QueuePolicy)
    geo: GeoPolicy = field(default_factory=GeoPolicy)
    tick_s: float = 0.1

    def with_overrides(self, **sections):
        """按段覆盖，测试和现场标定用；未知段直接报错，避免拼写错误静默生效。"""
        unknown = set(sections) - {'link', 'media', 'lora', 'queue', 'geo', 'tick_s'}
        if unknown:
            raise ValueError('未知配置段: ' + ', '.join(sorted(unknown)))
        return replace(self, **sections)


DEFAULTS = Policy()


def describe(policy=DEFAULTS):
    """给报告用的参数表：值、单位、来源。"""
    rows = [
        ('链路观测周期', policy.link.period_s, 's', 'v2 默认'),
        ('未确认判定 RTO', policy.link.ack_rto_s, 's', 'v2 硬上限'),
        ('判 UP 连续按期数', policy.link.recover_ok, '次', 'v2'),
        ('恢复等待 WTR', policy.link.hold_cycles, '周期', 'v2 / G.8031'),
        ('反馈陈旧阈值', policy.link.feedback_stale_s, 's', 'v2 2.45 s 上取整'),
        ('迟到窗口', policy.link.late_window_s, 's', '工程初值'),
        ('告警确认时限', policy.link.alert_deadline_s, 's', '工程初值'),
        ('LoRa 波特率', policy.lora.baud, 'bit/s', 'measured'),
        ('LoRa 每字节位数', policy.lora.bits_per_byte, 'bit', '8N1'),
        ('LoRa 单帧固定开销', policy.lora.fixed_overhead_s, 's', 'measured 下界'),
        ('LoRa 告警限频', 1 / policy.lora.min_interval_s, '帧/s', '工程初值'),
        ('LoRa 遥控预留', policy.lora.reserve_ratio * 100, '%', 'simulated'),
        ('LoRa 单帧上限', policy.lora.max_frame_bytes, 'B', '协议约束'),
        ('告警有效期', policy.queue.ttl_s, 's', '工程初值'),
        ('解除有效期', policy.queue.cleared_ttl_s, 's', '工程初值'),
        ('队列上限', policy.queue.max_items, '条', '工程初值'),
        ('媒体视频大小', policy.media.video_bytes, 'B', 'simulated'),
        ('媒体图片大小', policy.media.image_bytes, 'B', 'simulated'),
        ('媒体回升观察', policy.media.recover_hold_s, 's', '工程初值'),
    ]
    return [dict(name=n, value=v, unit=u, source=s) for n, v, u, s in rows]


def as_dict(policy=DEFAULTS):
    return asdict(policy)