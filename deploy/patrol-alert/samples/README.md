# 合成样例

- `events.jsonl`：同一事件的 4 个版本（疑似 → 复核 → 升级 → 解除），坐标为 `0,0`，明确是合成值，不是真实地点。
- `link_profiles.json`：本机回环用的三链路时延/丢包/带宽，全部为模拟参数。

这些文件只用于演示格式与恢复补传，不包含真实坐标、凭据、权重或大日志。读取示例：

```python
from patrol_alert.event import AlertEvent
from patrol_alert.store import read_jsonl

for row in read_jsonl('samples/events.jsonl'):
    print(AlertEvent.from_record(row))
```