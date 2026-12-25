> **免责声明 / Disclaimer**
>
> 本项目（含源码、DSH 插件、Windows 桌面程序、Linux 程序及相关文档）仅供学习、研究与技术交流使用，请勿用于商业用途或任何非法目的。使用者应确保对相关光盘、镜像及其中的内容拥有合法权利，并自行承担因使用本项目产生的一切责任。本项目不分发任何受版权保护的视频内容；如权利人认为本项目侵犯其合法权益，请通过本仓库的 Issue 通知我们，我们将在接到通知并核实后及时对相关内容进行归档或删除。
>
> *This project (source code, DSH plugin, Windows desktop app, Linux program and their documentation) is provided for learning, research and technical exchange only. Do not use it for commercial or illegal purposes. You must ensure that you have the lawful right to access the discs, images and content involved, and you are solely responsible for your use of this project. This project does not distribute any copyrighted video content. If you believe it infringes your rights, please notify us through a GitHub Issue of this repository; the relevant content will be archived or removed promptly once the notice is received and verified.*

# 隐藏视频导出（Linux 版）

把光盘或 ISO 镜像里"看不见"的视频导出到磁盘。直接读取 ISO 9660 / Joliet 结构，
所以对"目录位被清掉""2 KB 假条目""大小被 32 位截断"这些藏法都有效。

- 纯 Python 3 标准库，**无第三方依赖**
- 自带浏览器 GUI（不依赖 GTK/Qt/X11 开发库），也可纯命令行运行
- 数据只在本机处理，界面仅监听 `127.0.0.1`

## 依赖

- Python 3.8 或更新版本
- 读真实光驱需要权限（见下）

检查：

```bash
python3 --version
```

## 运行（图形界面）

```bash
python3 hidden-media-export.py
```

程序会启动本地服务并自动打开浏览器（地址形如 `http://127.0.0.1:随机端口/`）。
页面上选择光驱或填镜像路径 → 扫描 → 勾选 → 导出。

远程服务器或没有浏览器时：

```bash
python3 hidden-media-export.py --no-browser --port 8080
# 然后在本地浏览器访问，或先建隧道：
# ssh -L 8080:127.0.0.1:8080 user@server
```

## 运行（命令行）

```bash
# 只扫描，列出隐藏文件
python3 hidden-media-export.py --scan /dev/sr0

# 导出全部隐藏媒体到默认目录
python3 hidden-media-export.py --export /dev/sr0

# 指定目录、限制数量、连可见项一起导出
python3 hidden-media-export.py --export ./disc.iso -o ~/Videos/out --max 2 --visible

# 扫描结果输出 JSON，便于脚本处理
python3 hidden-media-export.py --scan /dev/sr0 --json
```

常用参数：

| 参数 | 说明 |
|---|---|
| `--scan TARGET` | 只扫描 |
| `--export TARGET` | 导出隐藏媒体 |
| `-o, --out DIR` | 导出目录，默认 `~/Videos/隐藏视频导出` |
| `--max N` | 最多导出 N 个 |
| `--visible` | 连正常可见的媒体一起导出 |
| `--no-probe` | 跳过 MP4 明文校验 |
| `--json` | 扫描输出 JSON |
| `--gui` | 强制图形界面（默认无参数时即图形界面） |

`TARGET` 可以是 `/dev/sr0`、`/dev/cdrom`、挂载点（程序会反查设备），或 `.iso` 文件。

## 光驱权限

读取 `/dev/sr0` 通常需要 root，或把用户加入 `cdrom` 组：

```bash
ls -l /dev/sr0
sudo usermod -aG cdrom "$USER"
# 重新登录后生效
groups | grep cdrom
```

临时用一次可以：

```bash
sudo python3 hidden-media-export.py --scan /dev/sr0
```

注意：`sudo` 启动的图形界面仍以 root 运行浏览器打开等动作，更推荐把用户加入 `cdrom` 组后普通权限使用。
ISO 镜像文件不受此限制。

## 安装成系统命令（可选）

```bash
./install.sh
# 安装到 ~/.local/bin/hidden-media-export，并写入应用菜单项
# 同样支持 PREFIX=/usr/local ./install.sh
```

之后可以直接运行 `hidden-media-export`，或在应用菜单里找到「隐藏视频导出」。

## 打包成单文件可执行程序（可选）

仓库里提供了 `build-binary.sh`，在 **Linux 上**执行：

```bash
./build-binary.sh
# 产出 dist/hidden-media-export
```

它使用 PyInstaller 把脚本和 Python 运行时打成一个可执行文件，目标机器无需安装 Python。
（PyInstaller 不能跨平台交叉打包，所以必须在 Linux 上构建。）

## 判定规则

同时解析 ISO 9660 主目录树与 Joliet 目录树：

| 原因 | 含义 |
|---|---|
| `not-in-joliet` | 主树有、Joliet 里没有 |
| `joliet-stub` | Joliet 中是同名但大小/位置不符的假条目 |
| `hidden-flag` | 目录记录带隐藏属性 |
| `joliet-hidden-only` | 只在 Joliet 树中被隐藏 |

另外处理：

- **目录伪装成文件**：目录位被清掉、标成"隐藏+关联文件"的 2 KB 假条目，实际 extent 仍是目录；
- **大小被 32 位截断**：声明大小为 `2147483647` 时，沿 MP4 盒子链还原真实长度。

## 限制

- 仅支持 ISO 9660 / Joliet（CDFS）。纯 UDF、音频 CD、蓝光不支持。
- 多区段（multi-extent）文件只列出不导出。
- 深度校验（时长/分辨率/明文）目前只覆盖 MP4。
- 导出先写 `.part`，完成才改名；失败会删除临时文件。

## 安全说明

- 服务只绑定 `127.0.0.1`，不对外网开放，不上传任何数据。
- 端口默认随机；如需固定端口用 `--port`。
- 页面与 API 均无鉴权，请勿把端口直接暴露到公网。

## 许可证

MIT
