# 构建与复查

这是 XIVCinema 0.6.0 的对应源码，Windows x64。编译需要 .NET 10 SDK、卫月国服 Hooks/dev（使用了 API 15.0.5.0 和 FFXIVClientStructs 7.58.1.9744）、Microsoft.Web.WebView2 1.0.4314.35 NuGet 包；运行测试还需要 WebView2 Runtime 和 D3D11。本机测试采用 .NET SDK 10.0.404。

1. 在源码根目录打开 PowerShell，先用 `dotnet --version` 确认是 10.x；多 SDK 并存时使用 10.x 的 dotnet.exe，并设置 DOTNET_ROOT 和 PATH。
2. 运行 `.\Build.ps1`，默认只编译并跑离线测试，不进入游戏、不安装、不发送小队聊天。NuGet 初次还原可能联网。通过 `-DalamudHooks '实际路径'` 可修改编译用的 Hooks/dev 路径。
3. 可选 `.\Build.ps1 -CheckBili`：额外向 B 站查询测试稿件公开元数据，验证官方外链和官网正片页面的播放器布局与静态资源；测试程序拦截视音频和其他请求。不进行真实播放。
4. 可选 `.\Build.ps1 -Bench`：本地 1920×1080、60 fps 的合成 H.264 色条，包含静态及动态弹幕标记，实际 WebView2，分别向 1080p / 720p 缓冲区交付 5.4 秒。可单独运行 `dotnet Tests\bin\Release\net10.0-windows\Cinema.Tests.dll bench probe 60`。测试专用短时等待句柄不修改系统计时精度；每帧在 y≥200 区域采样、按采样值去重，排除顶端弹幕，不把弹幕移动当作新视频帧。不同硬件、驱动、系统负载和屏幕刷新率下结果会变；不是游戏实测。
5. 可选 `.\Build.ps1 -Stage '一个全新目录'`：生成带 SHA-256 清单的本地 PowerShell 安装工具和运行文件。发布时请随包分发该版源码、文档及许可证。不要将 Tests、ChatProbe、LoadCheck、bin/obj、个人配置或用户数据当作游戏插件部署。

## 验证的边界

- Tests 将产品 Core、Player 和 TextureUpload 源文件直接编译进测试程序。core 覆盖 BV/分 P、协议、计票、时钟、衰减、颜色和 AVFX；gpu 读回真实 D3D11 动态材质，将 AVFX 文件里的半精度顶点和索引投影到**自建**深度缓冲及房间着色器；web/duet 使用实际 WebView2、拦截的本机合成测试视频，只有消息传输和游戏环境是模拟的。离线视频是带时间码的合成色条、12 秒、无音乐。CINEMA_OFFLINE_TEST 条件代码不会进入正式 DLL。
- sound 使用单独的 4 秒白噪声样本，检测播放器输出的实际音频采样均方根；分析节点之后固定零增益，扬声器不会播放它。测试不要直接用外部播放器打开 noise.mp4。
- ChatProbe 将同一 PartyChat.cs 接到合成的 IHandleableChatMessage 上，使用已安装的 Dalamud/Lumina 数据类型和测试玩家。CINEMA_CHAT_TEST 直接排除原生发送方法，换成内存接收器，测试消息原文、回显、DEBUG、关闭清空、限频、权限与解绑。正式 DLL 不含测试接收器。
- LoadCheck 对发布 DLL 检查依赖解析、JIT、结构大小、旧配置迁移和原生资源构造，不实例化插件，不执行任何游戏函数。可单独运行 `dotnet run --project LoadCheck -c Release -- "插件目录" "Hooks/dev目录"`。
- 插件依赖运行时的原生场景 API。没有运行中的游戏，离线程序无法确认国服的实机材质、灯光、聊天送达和跨机音画表现。请参照 README.zh-CN.md 实机验收。
- 国服兼容性、移除期间的资源顺序及 DLL 版本请在每次游戏更新后复核。不要移除原生结构检查来强行加载。

- portal 只在测试中提供纯色占位页与本地合成色条，验证双控制器、交互窗口、重挂、回到暂停时间、真实源尺寸、1080p 图集与登录遮罩停帧。没有真实身份或账号登录。site 和 shell 在可选模式下只允许官方页面与播放器脚本、样式；无法因此断言真实用户能登录或能选到特定清晰度。
- stereo 单独以生成的单声道和仅左声道噪声进行实测。目的端固定零增益且测试浏览器静音，真实 Web Audio 双通道分析节点读取均方根；不发声，不与游戏混音。不要外放测试素材。
- Packaging/Roundtrip.ps1 可在退出游戏后运行：指定 -Package 已生成的目录，-Original 旧版插件目录（仅 0.1、0.2、0.3、0.4.0 或 0.5.0），或用 -Fresh 测试首次安装。它在单独的带标记测试目录内测试回滚，不会写入实际插件目录，也不读取浏览器资料。测试会在本地副本保留原清单，不要对外发送。
- 本版沿用 0.2 的浏览器资料目录及 XC2 协议；配置在内存迁移到 v4，下次更改设置时通过卫月的存储接口写入。测试程序与生产程序共用 JS、音频矩阵、画面和进度逻辑。

- projection 用真实 WebView2、独立 D3D11 窗口取帧和第二个 D3D11 设备上的动态纹理，检查像素、移动弹幕、开关、切换兼容回退和分辨率、上传及灯光采样。刻意模拟一次不支持高速取帧，日志中的该次 NotSupportedException 是测试输入。仅采集新建测试播放器，不采集其他窗口。
- 可选 site 使用公开官网播放器文档和静态资源，禁止网络媒体与评论请求；额外把本地静音合成视频和测试色块置于测试页的实际视频元素、弹幕层，验证投影像素和交互窗口开关的可达性。不取真实稿件内容或评论。不会向网站发弹幕。所有模拟和色块都只存在于 Tests。
- Tests/motion60.mp4 重建命令：`ffmpeg -hide_banner -n -loglevel error -f lavfi -i testsrc2=size=1920x1080:rate=60:duration=12 -f lavfi -i anullsrc=r=48000:cl=stereo -c:v libx264 -threads 2 -preset veryfast -crf 28 -g 60 -pix_fmt yuv420p -c:a aac -b:a 48k -shortest -movflags +faststart Tests/motion60.mp4`。仅 12 秒合成图形与静音，无第三方媒体。

## 源码位置

- XIVCinema/Core：媒体白名单、屏幕坐标和网格、AVFX 生成、衰减与取色、投票及队伍协议。
- XIVCinema/Native：游戏资源、VFX、动态纹理上传、原生场景点光源。
- XIVCinema/Game：实时地图与小队读取，小队聊天适配层。
- XIVCinema/Player：WebView2 单独 STA，独立登录窗口、画质重挂、空间双声道、官方弹幕层控制、Windows.Graphics.Capture 的独立 MTA 工作线程、兼容取帧、帧交换、B 站控制脚本、本机标题、待机和校准图。
- XIVCinema/Plugin.cs、MainWindow.cs：生命周期及控制面板。ImGui 不绘制银幕。
- Packaging：实际安装器模板与构建时清单替换。请使用 Stage.ps1 生成的安装器，不要直接运行未嵌入哈希的模板。


### 0.6.0 · 多人、时钟和退出
- 同片联映的统一阈值见 `CinemaRoom.SyncTolerance`。新快照和播放中本地核对共用绝对值判断，恰好 ±1.000 秒不动，±1.001 秒越界。双精度边界仅保留 1 纳秒浮点误差。房主本机切画质的保护逻辑独立，不用作队员联映阈值。
- `watch` 使用真实 WebView2 和本地无声色条，只有一次房主快照，分别主动制造快 1.65 秒、慢 1.55 秒，检查恢复与额外导航次数。两次快照之间的检查需要不同的同向样本；最后快照超过 33.5 秒时，即使播放器刚结束长时间缓冲也等待新参考。运行：`dotnet Tests\bin\Release\net10.0-windows\Cinema.Tests.dll watch probe`。
- 同一快照至多进行一次偏差重载、一次页内补定位。刷新后设 12 秒防连刷间隔。输出的误差是播放器采样值与参考时钟的差，不是两台机器同时拍摄银幕所得的差。
- core / SharingTests 验证 8 个逻辑客户端取得同一放置变换、3 种状态下的 30 秒节拍、队列和选票受发出时间而非网络抵达顺序控制、回绕及重发。XC2 保留原来的 180 字节限制，队长把排序结果放在原有列表并重映射选票，不通过新字段发送历史。
- boundary 用真实 WebView2 播放本机静音视频，暂停在 5 秒，改变房主参考时间，记录是否有重新导航、额外 seek 和加减速；时钟采用模拟间隔。duet 同时运行两个独立的播放器，验证一个观众超出容差时仅刷新该播放器。命令范例：dotnet Tests\bin\Release\net10.0-windows\Cinema.Tests.dll boundary probe。
- exit 使用独立测试目录、合成静音网页和可丢弃的测试宿主。根据测试控制器返回的进程号，持有进程句柄等待退出，同时另一测试实例须始终存活。包括播放、登录、仅账号页、画质页、播放器线程暂时不响应、重新打开、模拟宿主退出且不执行 Dispose。不会对游戏进程或个人浏览器做测试。若测试环境拒绝嵌套 Windows 作业，退出保护断言会失败；正常关闭路径不要求使用作业。
- 软件不记录个人登录字段，DEBUG 只在当前登录期临时存在。没有新增配置字段，继续使用配置格式 4；不迁移或导出浏览器资料。

### 0.6.0 · 尺寸与恢复测试
- `-Bench` 还会执行 `dotnet Tests\bin\Release\net10.0-windows\Cinema.Tests.dll fit probe`。使用全像素标量对照、随机参考、正常黑边及错误缓冲区测试；模拟真实 1440×810 自有离屏窗口映射至 1920×1080 纹理、临时错误窗口大小触发兼容和自动复位。测试中的 Unexpected host size 由临时改变 6 个像素刻意触发，验证只重试一次、不重新导航。普通 WebView2 用户资料和其他应用窗口均不参与。
- 已对 75% 形状作专门处理，不会对普通上下或左右黑边自动裁切。插值仅影响显示，不会增加实际分辨率。硬件支持时用 AVX2，否则用标量，均在独立 MTA 工作线程执行。
