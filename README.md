> **免责声明 / Disclaimer**
>
> 本项目（含源码、DSH 插件、Windows 桌面程序、Linux 程序及相关文档）仅供学习、研究与技术交流使用，请勿用于商业用途或任何非法目的。使用者应确保对相关光盘、镜像及其中的内容拥有合法权利，并自行承担因使用本项目产生的一切责任。本项目不分发任何受版权保护的视频内容；如权利人认为本项目侵犯其合法权益，请通过本仓库的 Issue 通知我们，我们将在接到通知并核实后及时对相关内容进行归档或删除。
>
> *This project (source code, DSH plugin, Windows desktop app, Linux program and their documentation) is provided for learning, research and technical exchange only. Do not use it for commercial or illegal purposes. You must ensure that you have the lawful right to access the discs, images and content involved, and you are solely responsible for your use of this project. This project does not distribute any copyrighted video content. If you believe it infringes your rights, please notify us through a GitHub Issue of this repository; the relevant content will be archived or removed promptly once the notice is received and verified.*

# Hidden Media Export · 隐藏视频导出

把光盘或 ISO 镜像里"看不见"的视频导出来。

有些宣教片/资料盘在资源管理器里只显示一个播放器 exe，实际却占满整张光盘——视频被
ISO 9660 / Joliet 的目录手法藏起来了。这个项目直接解析光盘文件系统，把隐藏的媒体
读出来写成普通文件，并校验视频是否为明文可播。

同一个项目提供三种形态：

| 形态 | 位置 | 说明 |
|---|---|---|
| DeepSeek Harness 插件 | [`dsh-plugin/`](dsh-plugin/) | 在对话中调用 `export_hidden_media` 工具 |
| Windows 桌面程序 | [`desktop-app/`](desktop-app/) | 单文件 exe，WinForms 界面，免安装 |
| Linux 程序 | [`linux-app/`](linux-app/) | 单文件 Python，浏览器 GUI + 命令行 |

## 能识别的隐藏手法

- **Joliet 隐藏**：文件存在于 ISO 9660 主目录树，但 Joliet（资源管理器实际读取的树）中没有，
  或只留下一个 2 KB 的假条目 → `not-in-joliet` / `joliet-stub`。
- **隐藏属性**：目录记录带隐藏标志 → `hidden-flag`。
- **目录伪装成文件**：目录位被清掉、标成"隐藏+关联文件"的 2 KB 假条目，实际 extent 仍是目录，
  插件会检查 `.\0` 自记录并继续下钻。
- **大小被 32 位截断**：声明大小为 `2147483647`（2 GB-1）时，沿 MP4 盒子链
  （`ftyp → moov → uuid → mdat`）还原真实长度。

导出后会读取 MP4 的样本表并逐个解析首个视频样本的 NAL 单元：长度与类型合法且正好铺满
样本 → 判定为**明文可播**，否则提示结构异常。

## 目录结构

```
hidden-media-export/
├── dsh-plugin/          DeepSeek Harness 插件（零依赖 ES Modules）
│   ├── index.js         工具定义与流程
│   ├── lib/             ISO 解析、隐藏判定、导出、MP4 校验
│   ├── locale/          中英文显示名
│   └── test/            合成隐藏镜像生成器与测试套件
├── desktop-app/         Windows WinForms（C#，.NET Framework 4.8）
│   ├── src/             DiscSource / Iso9660 / Scanner / MediaProbe / Exporter / MainForm
│   ├── build.ps1        用系统自带 csc.exe 编译
│   └── README.md
├── linux-app/           Linux / 跨平台（Python 3，标准库）
│   ├── hidden-media-export.py   单文件程序（GUI + CLI）
│   ├── install.sh / build-binary.sh
│   └── README.md
└── LICENSE              MIT
```

## 快速开始

### 1. DSH 插件

把 `dsh-plugin/` 目录装到 DeepSeek Harness 的当前配置（插件页 → 添加插件 → 选目录），
或让助手用 `plugin_manager install_bundle` 安装。安装后对助手说"导出 E 盘里隐藏的视频"。

详见 [`dsh-plugin/README.md`](dsh-plugin/README.md)。

### 2. Windows 桌面程序

需要 Windows 10/11 x64 与系统自带的 .NET Framework 4.8。

```powershell
cd desktop-app
powershell -ExecutionPolicy Bypass -File build.ps1   # 生成 HiddenMediaExport.exe
```

运行 exe → 选择光驱或镜像 → 扫描 → 勾选 → 导出。详见 [`desktop-app/README.md`](desktop-app/README.md)。

### 3. Linux 程序

```bash
cd linux-app
python3 hidden-media-export.py                 # 浏览器 GUI（127.0.0.1）
python3 hidden-media-export.py --scan /dev/sr0
python3 hidden-media-export.py --export /dev/sr0 -o ~/Videos/out
```

读 `/dev/sr0` 需要 root 或 `cdrom` 组权限；ISO 镜像不受限制。可 `./install.sh` 安装为系统命令，
或 `./build-binary.sh` 用 PyInstaller 打成单文件。详见 [`linux-app/README.md`](linux-app/README.md)。

## 限制

- 仅支持 ISO 9660 / Joliet（CDFS）。纯 UDF、音频 CD、蓝光不支持。
- Windows 读取原始光驱需要管理员权限；Linux 需要 root 或 `cdrom` 组。
- 多区段（multi-extent）文件只列出不导出。
- 深度校验（时长/分辨率/明文）目前只覆盖 MP4。

## 开发与测试

插件自带测试镜像生成器（Python）与测试套件（Node）：

```bash
cd dsh-plugin
python3 test/make_test_iso.py      # 生成 test/test-hidden.iso
node test/suite.mjs                # 需要可用的 Node 18+
```

## 许可

MIT，见 [LICENSE](LICENSE)。
