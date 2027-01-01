# XIVCinema 0.6.0 · 来源与许可

XIVCinema 源自 0.1.0.0 版项目。此次发行重新实现了场景、媒体、队伍状态、界面、验证和部署流程。**不分发旧插件、会话记录、账号资料、第三方视频、游戏资源或游戏客户端。** 

## 分发的代码

- 本次插件及相应新增源码按 GNU GPL v3.0（GPL-3.0-only）提供，无担保。完整文本见 LICENSE、LICENSE-GPL-3.0.txt 或 XIVCinema/LICENSE。
- SAD777A / [PrismStage](https://github.com/SAD777A/PrismStage/tree/ef8797ad3e8127931c44056158826d95076924ec)，GNU GPL v3.0，提交 ef8797ad3e8127931c44056158826d95076924ec。XIVCinema 于 2026-12-30 UTC 改写了 AvfxBinaryWriter、StudioAvfxBuilder、StageLayout、NativeVfxBridge、AvfxMemoryLoader 和 TextureMemoryLoader；逐文件保留上游路径。调整包括专用双面银幕、深度写入、材质路径与回收、异常处理和仅视频用途。D3D11 动态写入方案亦参考其 StageVideoSurface。保留原作者及贡献者权利，具体见源代码和许可证。
- Microsoft.Web.WebView2 1.0.4314.35，© Microsoft Corporation。仅分发 x64 WebView2Loader.dll 和 Microsoft.Web.WebView2.Core.dll。分发条款及第三方声明见 WebView2-LICENSE.txt、WebView2-NOTICE.txt。Edge WebView2 Runtime 不在包内。
- 对应源码和构建说明见 [GitHub v0.6.0](https://github.com/3033177220/XIVCinema/tree/v0.6.0)、同版 Release 的源码包或安装包内的 Source.zip。Tests/fixture.mp4 为本地合成的 12 秒测试图及静音音轨；Tests/noise.mp4 与 Tests/noise-left.mp4 为 4 秒合成白噪声及其左声道版本。Tests/motion60.mp4 是 FFmpeg testsrc2 生成的 12 秒 1080p60 测试图及静音音轨。四者仅用于本地合成画面测试，不包含歌曲、网络视频或用户媒体，不随插件载入游戏。

## 主机提供的依赖与技术参考（未捆绑）

- Windows.Graphics.Capture、Direct3D 11、WinRT：使用 Windows 自带系统组件，依照 Microsoft Windows SDK 公开接口编写本机播放器窗口取帧；未分发 SDK 或系统 DLL。
- [Dalamud](https://github.com/goatcorp/Dalamud) API 15，GPL v3；国服本机编译使用 15.0.5.0。Dalamud、Lumina、InteropGenerator.Runtime、TerraFX.Interop.Windows 等均使用宿主已有程序集。
- [aers/FFXIVClientStructs](https://github.com/aers/FFXIVClientStructs/tree/8e4cbd976380af0d0884f7453fa12e4b968efebf) 的 7.58.1.9744 类型及图形、队伍、时间接口。[上游许可](https://github.com/aers/FFXIVClientStructs/blob/8e4cbd976380af0d0884f7453fa12e4b968efebf/LICENSE)。
- [Etheirys/Brio](https://github.com/Etheirys/Brio/tree/5456317eeeabdddeb9ef87f3e9c915433a8ecc0b) （GNU GPL v3.0）的游戏点光源创建、更新和清理实践；[上游许可](https://github.com/Etheirys/Brio/blob/5456317eeeabdddeb9ef87f3e9c915433a8ecc0b/LICENSE)。未捆绑该插件。
- [MnFeN/Simulant](https://github.com/MnFeN/Simulant)、[0ceal0t/Dalamud-VFXEditor](https://github.com/0ceal0t/Dalamud-VFXEditor) 的 AVFX 相关资料，参见上游 PrismStage 致谢。
- 对照过 [PlayX 的媒体实体](https://github.com/sk89q/playx/blob/29defa7965b6ad711cee00050f75f4439039fae6/src/PlayX/lua/entities/gmod_playx/cl_init.lua)、[Media Player 的场景放映](https://github.com/samuelmaddock/gm-mediaplayer/blob/b7854a3dd9f6c005c4ace41f973bf21012bdbaa9/lua/mediaplayer/players/entity/cl_init.lua)、[房间快照](https://github.com/samuelmaddock/gm-mediaplayer/blob/b7854a3dd9f6c005c4ace41f973bf21012bdbaa9/lua/mediaplayer/players/base/sh_snapshot.lua)、[投票跳过](https://github.com/samuelmaddock/gm-mediaplayer/blob/b7854a3dd9f6c005c4ace41f973bf21012bdbaa9/lua/mediaplayer/players/components/voteskip.lua) 的行为。只参考交互和功能，不包含其 Lua、模型、贴图、音频。FF14 版以游戏小队为边界，采用有限频率的完整快照，不声明与任何第三方插件完全相同。
- [Bilibili 官方外链播放器](https://player.bilibili.com/) 、官网正片页、官方账号页面与公开稿件信息接口。视频由官方页面在用户自己的 WebView2 中播放，不提取媒体直链、不代理流量、不向队员传输媒体。

上述项目、游戏和平台的名称与商标归各自权利人所有。本项目不是官方产品。

### FFXIVClientStructs 许可原文

MIT License

Copyright (c) 2021-2023 aers

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
