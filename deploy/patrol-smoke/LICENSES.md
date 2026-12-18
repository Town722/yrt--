# 许可与署名

V1.1 新增两段仅用于回放的 Wikimedia Commons 道路视频。原片不随包分发。`runs/road-*/` 中的接触表和证据只做抽帧、缩放、标时或叠框，沿用原素材许可。原文件下载地址和 SHA256 见 manifest.csv，发布方 SHA1 见 logs/roads.csv。

- Thomas Farley，Driving in The Beaver Dam Wash National Conservation Area，CC0，https://commons.wikimedia.org/?curid=90652007 。
- Miha Lesjak，Volkswagen Touareg 2014 3.0 V6 TDI - Mountain drive POV，CC BY 3.0，https://commons.wikimedia.org/?curid=115915227 ，https://creativecommons.org/licenses/by/3.0/ 。
- FIRESENSE 另含 Database 836749 其余片段的回放、接触表和失败证据，署名与许可同下。没有将道路视频或 FIRESENSE 用于训练。

本模块配套源码、训练逻辑及 Ultralytics 派生模型按 AGPL-3.0 交接，全文见 LICENSE。仅限本次本地研究交接，运行包和对应源码包应配套保留。不要据此推定整车工程、原始媒体或第三方库也采用相同许可；对外分发、网络服务或闭源商用前需核对全部权利及 Ultralytics Enterprise 许可需求。无外部发布。

- Ultralytics YOLO26n/s v8.4.0，https://github.com/ultralytics/assets/releases/tag/v8.4.0 ，框架 8.4.80，https://www.ultralytics.com/license 。预训练权重本身不是烟雾检测器，源码包不含权重。
- D-Fire：GAIA, solutions on demand，https://github.com/gaia-solutions-on-demand/DFireDataset 。图像论文：Pedro Vinícius Almeida Borges de Venâncio、Adriano Chaves Lisboa、Adriano Vilela Barbosa，Neural Computing and Applications (2022)，DOI 10.1007/s00521-022-07467-z。感谢 HPWREN / UC San Diego、Center for Wildfire Research, FESB, University of Split、FireNet / Jadon et al.。Kaggle 镜像 API 标 CC0，不能覆盖不同原始提供者条款。原图、拼图和对应失败截图不放入移交压缩包，仅给本机索引和生成方法。
- AI For Mankind、HPWREN，https://github.com/aiformankind/wildfire-smoke-dataset ，V2 标注 CC BY-NC-SA 4.0；本次未下载成功、未训练。后续加入需重新核对非商业、署名及相同方式共享条件。
- FIRESENSE Database，Nikos Grammalidis、Kosmas Dimitropoulos、Enis Cetin，https://doi.org/10.5281/zenodo.836749 ，CC BY 4.0，https://creativecommons.org/licenses/by/4.0/ 。样例使用 smoke_videos.1407.zip 的 testpos01.817.avi，转码 H.264、去音频；演示、截图与拼图另做缩放、抽帧、叠框和状态字样。FIRESENSE 衍生媒体保留 CC BY 4.0。
- 行车补充：Illegitimate Barrister，Driving southbound on I-270 from Shady Grove Road to the I-270 Spur (1 June 2026)，https://commons.wikimedia.org/wiki/File:Driving_southbound_on_I-270_from_Shady_Grove_Road_to_the_I-270_Spur_(1_June_2026).webm ，CC BY-SA 4.0，https://creativecommons.org/licenses/by-sa/4.0/ 。`drive*.jpg`、`runs/drive/evidence/` 是其抽帧、缩放或叠框衍生物，仍按 CC BY-SA 4.0 提供。原视频不入包。
- Windows 环境主要依赖：PyTorch/torchvision、NumPy、PyAV、psutil 为 BSD 系，OpenCV 和 ONNX 为 Apache-2.0 系，ONNX Runtime 为 MIT。安装元数据及体积见 `logs/dependencies.csv`。程序使用 PyAV 链接的编解码器，FFmpeg、H.264、libx264 和二进制轮子各自条款仍适用；不随包分发运行库。来源见 requirements 锁文件、PyPI 同名项目和 https://pytorch.org/ 。
