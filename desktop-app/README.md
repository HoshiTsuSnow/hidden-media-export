> **免责声明 / Disclaimer**
>
> 本项目（含源码、DSH 插件、Windows 桌面程序、Linux 程序及相关文档）仅供学习、研究与技术交流使用，请勿用于商业用途或任何非法目的。使用者应确保对相关光盘、镜像及其中的内容拥有合法权利，并自行承担因使用本项目产生的一切责任。本项目不分发任何受版权保护的视频内容；如权利人认为本项目侵犯其合法权益，请通过本仓库的 Issue 通知我们，我们将在接到通知并核实后及时对相关内容进行归档或删除。
>
> *This project (source code, DSH plugin, Windows desktop app, Linux program and their documentation) is provided for learning, research and technical exchange only. Do not use it for commercial or illegal purposes. You must ensure that you have the lawful right to access the discs, images and content involved, and you are solely responsible for your use of this project. This project does not distribute any copyrighted video content. If you believe it infringes your rights, please notify us through a GitHub Issue of this repository; the relevant content will be archived or removed promptly once the notice is received and verified.*

# 隐藏视频导出器（HiddenMediaExport.exe）

把光盘或 ISO 镜像里“看不见”的视频直接导出来的 Windows 桌面程序。单文件、免安装。

## 运行要求

- Windows 10 / 11（64 位）
- .NET Framework 4.8 —— Windows 10 1903 以后系统自带，无需另装
- 读取真实光驱建议以管理员身份运行

整个程序只有一个 `HiddenMediaExport.exe`，没有 DLL、没有运行库、不写注册表。

## 使用

1. 插入光盘。程序启动后会自动列出所有 CD/DVD 驱动器。
   - 如果用的是镜像文件，点 **镜像...** 选择 `.iso` 等文件。
2. 点 **扫描**。左侧列出全部媒体文件：
   - **状态**：`隐藏` / `可见`
   - **隐藏原因**：不在 Joliet 目录视图中 / Joliet 中是小尺寸假条目 / 目录记录带隐藏标志
   - 隐藏项默认已勾选
3. 选择导出目录（默认 `%USERPROFILE%\Videos\隐藏视频导出`），点 **导出选中**。
4. 完成后可双击某一行在资源管理器中定位文件；右侧面板显示大小、时长、分辨率、编码、MD5、以及“是否明文可播”。

导出过程中可以点 **停止**；已经写好的文件会保留，未完成的临时文件会自动删除。

## 判定规则

程序同时解析光盘上的两套目录：

| 原因 | 含义 |
|---|---|
| 不在 Joliet 目录视图中 | ISO 9660 主目录树有，资源管理器看到的 Joliet 树里没有 |
| Joliet 中是小尺寸假条目 | 同名条目大小/位置对不上，通常是 2 KB 的占位记录 |
| 目录记录带隐藏标志 | 目录记录自身设置了隐藏属性 |

没有 Joliet 的普通 ISO 9660 光盘按“正常可见”处理，不会误报。

程序还会处理两种更隐蔽的手法：

- **目录伪装成文件**：目录记录被清掉目录位、标成“隐藏+关联文件”，看起来只是一个 2 KB 文件，常规读取器不会进入。程序会检查该 extent 是否以合法的 `.\0` 目录记录开头，是则照常向下遍历。
- **大小被 32 位截断**：作者工具把超过 2 GB 的文件写成 `2147483647` 字节。程序沿 MP4 的盒子链（`ftyp → moov → uuid → mdat`）算出真实长度，必要时用下一个文件的起始位置和光盘末端作为上界。

## 明文校验

勾选“校验 MP4 是否明文可播”后，程序会读取 MP4 的盒子结构和样本表，并**逐个解析首个视频样本中的 NAL 单元**：

- 所有 NAL 长度前缀与类型合法，且正好铺满该样本 → 判定为 **明文，可直接播放**
- 结构缺失或对不上 → 判定为 **结构异常，可能被加密**

这一步只读取文件头部，不影响导出速度。AVI/VOB/MKV 等只识别容器，不给明文结论。

## 命令行模式（可选）

便于批处理或排查：

```
HiddenMediaExport.exe --selftest "E:" report.txt
HiddenMediaExport.exe --export "E:" "D:\out" report.txt 1
HiddenMediaExport.exe --uicheck ui.txt
```

- `--selftest`：只扫描，把卷信息和文件清单写进 report.txt
- `--export`：扫描并导出隐藏项，最后一个参数是最多导出几个文件（0 表示全部）
- `--uicheck`：构建一次窗口并输出控件布局，用于回归检查

## 目录不可写 / “访问被拒绝”

程序启动时会先对默认导出目录做一次真实写入测试：

- 能写 → 正常使用；
- 不能写 → 自动改用可写位置，并在启动提示里告诉你改到了哪里（导出框里显示的就是最终目录）。

导出前还会再测一次你选的目录。如果仍不可写，会弹窗说明原因，并给出一个可写目录，确认后继续导出。

最常见的两个原因：

1. **程序以受限权限运行**（低完整性）。此时桌面、文档、视频目录一律不可写，通常是程序从聊天窗口、下载卡片或其它受限进程里被打开，继承了一个受限令牌。
   - 直接点“导出”即可：导出框里已经是程序自动选好的可写目录。
   - 想存到桌面/视频目录：关闭程序，**从资源管理器双击 `HiddenMediaExport.exe`** 重新打开。
2. **Windows“受控文件夹访问”或杀毒软件**拦截了对桌面/文档的写入。可在 Windows 安全中心把本程序加入允许列表，或直接导出到 `D:\` 之类的普通目录。

程序不会留下“看起来成功、其实是残缺文件”的结果：数据先写入 `.part`，全部写完才改名；失败会删除临时文件。

## 重新编译

需要 .NET Framework 自带的 C# 编译器（Windows 自带）：

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

源码在 `src/`：

| 文件 | 作用 |
|---|---|
| `DiscSource.cs` | 打开光驱/镜像，按 2048 字节扇区对齐读取 |
| `Iso9660.cs` | ISO 9660 / Joliet 双树解析 |
| `Scanner.cs` | 隐藏判定、扩展名过滤、文件名清洗 |
| `MediaProbe.cs` | 容器识别与 MP4 明文校验 |
| `Exporter.cs` | 分块导出、`.part` 原子落盘、MD5 |
| `MainForm.cs` | WinForms 界面 |
| `Program.cs` | 入口与命令行模式 |

## 限制

- 仅支持 ISO 9660 / Joliet（CDFS）。纯 UDF 光盘、音频 CD、蓝光不支持。
- 多区段（multi-extent）文件会被列出但不导出。
- 读取原始光驱在部分系统上需要管理员权限，否则会提示“无法打开光驱”。
- 导出速度取决于光驱，USB 光驱通常在 20 MB/s 左右。
