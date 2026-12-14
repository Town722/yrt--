# vendor/adaptive_fusion_v2.py 来源

- 来源文件：`D:\融合通信项目\01-源码\three-link\adaptive_fusion_v2.py`
- SHA-256：`910D59324BB1F1C0DBFBAAE92606C57CF78BEE37BE62C593BDFC566F6DA7E9C7`
- 大小：14069 字节
- 说明：该文件在 `origin/main`（9654671）中不存在，只存在于 D 盘工作副本，属于 v2 短报文实验的未提交成果。为了让本分支可独立测试与审查，原样复制一份，不改一行。
- 使用方式：`patrol_alert/v2_adapter.py` 只复用 `Policy`、`Path` 的 EWMA 与状态机；不调用 `Scheduler` 的发送决策，避免把"周期心跳"的假设带进告警业务。
- 若现场要跟随更新后的 v2，可设置环境变量 `PATROL_V2_PATH` 指向实际文件，适配层优先加载它。