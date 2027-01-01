<img align="right" width="100" alt="XIVCinema 影院图标" src="assets/icon.png">

# XIVCinema · 小队影院

在 FF14 的场景里放一块双面银幕，和小队一起看哔哩哔哩。银幕固定在世界坐标，角色和墙柱可以遮住它。队员各自播放，能独立设置画质、音量、弹幕和登录状态。

**Windows x64 · 国服 7.58 · 卫月 Dalamud API 15 · Edge WebView2 Runtime**

[下载与更新](https://github.com/3033177220/XIVCinema/releases/latest) · [完整说明与回滚](Packaging/README.zh-CN.md) · [从源码构建](Packaging/BUILD.md) · [许可与致谢](Packaging/THIRD_PARTY_NOTICES.md)

## 安装

在卫月 **设置 → 实验性功能 → 自定义插件仓库** 添加以下地址，启用并保存。刷新插件安装器，搜索 **XIVCinema**，安装并启用。

```text
https://raw.githubusercontent.com/3033177220/XIVCinema/main/repo.json
```

- **首次安装**：推荐订阅。每位一起看的队员都要安装，这不是 Penumbra 外观包。
- **离线分发**：[独立手动包](https://github.com/3033177220/XIVCinema/releases/download/v0.6.0/XIVCinema-0.6.0-Manual.zip) 无需脚本。完全退出游戏，将解压后的整个 `XIVCinema` 文件夹放到 `%APPDATA%\XIVLauncherCN\installedPlugins\`。播放 B 站视频仍需联网。
- **已有手动版**：不要安装两份。用 [备份升级包](https://github.com/3033177220/XIVCinema/releases/download/v0.6.0/XIVCinema-0.6.0-Setup.zip) 升级或按[迁移说明](Packaging/README.zh-CN.md)切换到订阅。订阅版直接在卫月更新。

## 第一次放映

| 谁来操作 | 命令 | 效果 |
| :-- | :-- | :-- |
| 自己 | `/cinema test` | 不联网点播、不发小队消息。用双色图试遮挡、方向和附近墙面的光照。 |
| 队长 | `/cinema host` | 按角色位置和朝向开房放置。需要换位置时用 `/cinema place`。 |
| 队员 | `/cinema party` | 主动加入，按队长的坐标创建同一块银幕。 |
| 任何人 | `/cinema bv BV1UW411J74N` | 用自己的 BV 号替换示例。空闲时播放，否则进入等候队列，分 P 可在 BV 后加 ` P2`。 |
| 任何人 | `/cinema` | 点播、投票、调灯光、声音和画质。优先票相同时先看最早的有效票，再看点播发送顺序。 |
| 自己 | `/cinema login`、`/cinema quality` | 在本机官方窗口登录，使用“官网正片”自行选择有权限的清晰度。 |
| 自己 | `/cinema off` | 收回银幕、停止本机播放器；队长使用时结束联映。 |

请先征得队友同意，并在同一世界、地图、分线和房间集合。**联映会真实发送小队聊天**，内容包括 BV、分 P、进度、放置参数、队列与投票。不传媒体和登录信息。本地隐藏仅针对识别到的协议行，未安装者仍能看到，服务器与日志也可能保留。想核对原文可用 `/cinema debug on`，看完用 `/cinema debug off`。

## v0.6.0 · 进度误差容许 1 秒

**请队长和队员一起更新。** 队长仍每 30 秒例行同步一次。播放中，队员还会用已有的房主时间在本机核对进度，不额外发聊天。

- 同片误差 **≤ 1.000 秒**：不跳转、不变速、不刷新。
- **超过 1 秒**：收到新快照时按有效样本校正偏差端。两次广播之间用两个同方向超差的样本确认，避免短暂抖动误刷。
- 首载或刷新冷却期可在当前页面重新定位，避免反复加载。缓冲、打开画质窗口或参考时间过期时暂缓校正。网络、加载和跨机时钟差异仍可能造成短时误差。
- `/cinema check` 查看本机偏差、校正次数、取帧路径和上传速率。需要立即核对用 `/cinema sync`。

## 画面与声音

视频等比例铺到世界银幕，不是 HUD 覆盖层。支持 720p / 1080p 纹理、官方弹幕、D3D11 取帧和兼容回退。三个局部光源根据画面颜色变化，夜间可照亮附近墙面和地面。空间立体声按镜头方向分配左右声道，默认 3 米内保持设定音量、25 米起无声。`/cinema mute` 只静音本机。

第三方插件，非官方产品。请遵守游戏与平台规则，了解账号及客户端稳定性风险。仅支持官方播放器允许播放的 B 站常规视频，不解锁会员或地区限制。游戏更新后请先确认兼容性。离线测试不等于实机多人联映验证。

[GPL-3.0-only](LICENSE) · 代码来源包括 [PrismStage](https://github.com/SAD777A/PrismStage)，详见[第三方声明](Packaging/THIRD_PARTY_NOTICES.md)。
