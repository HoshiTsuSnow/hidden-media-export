> **免责声明 / Disclaimer**
>
> 本项目（含源码、DSH 插件、Windows 桌面程序、Linux 程序及相关文档）仅供学习、研究与技术交流使用，请勿用于商业用途或任何非法目的。使用者应确保对相关光盘、镜像及其中的内容拥有合法权利，并自行承担因使用本项目产生的一切责任。本项目不分发任何受版权保护的视频内容；如权利人认为本项目侵犯其合法权益，请通过本仓库的 Issue 通知我们，我们将在接到通知并核实后及时对相关内容进行归档或删除。
>
> *This project (source code, DSH plugin, Windows desktop app, Linux program and their documentation) is provided for learning, research and technical exchange only. Do not use it for commercial or illegal purposes. You must ensure that you have the lawful right to access the discs, images and content involved, and you are solely responsible for your use of this project. This project does not distribute any copyrighted video content. If you believe it infringes your rights, please notify us through a GitHub Issue of this repository; the relevant content will be archived or removed promptly once the notice is received and verified.*

# 隐藏视频导出（Hidden media export）

一个 DeepSeek Harness 插件：把光盘或 ISO 镜像里"看不见"的视频直接导出来。

插件在你和助手的对话里注册一个工具 `export_hidden_media`；助手调用它即可扫描光盘、识别被隐藏的媒体、导出到磁盘，并校验 MP4 是否为明文可播。

## 安装（换一台电脑）

前提：目标电脑已安装 DeepSeek Harness（桌面版），且版本不低于本插件开发时的版本。

### 方式一：插件页面（推荐）

1. 解压 `dsh-hidden-media-export-0.2.0.zip`，得到同名文件夹。
2. 打开 DeepSeek Harness → **插件** → **添加插件**（Add plugin）。
3. 选择该文件夹（不是压缩包），确认安装。
4. 插件列表出现「隐藏视频导出」即安装成功。

### 方式二：让助手安装

把解压后的文件夹路径告诉助手，例如：

> 把这个本地插件装到当前配置：`D:\plugins\dsh-hidden-media-export-0.2.0`

助手会用 `plugin_manager` 的 `install_bundle` 完成安装与启用。

### 验证

安装后新开一个会话，问助手"扫描 E 盘里的隐藏视频"，助手应调用 `export_hidden_media`；也可以直接说"用插件扫一下这个光盘"。

> 插件安装是**按配置（profile）**生效的，装好后对该配置下的所有会话可用；卸载在插件页面操作。

## 用法

| 参数 | 说明 |
|---|---|
| `target` | 必填。盘符 `"E:"`、光盘上的文件夹 `"E:\\VIDEOS"`，或 `.iso` 路径 |
| `outputDir` | 导出目录；默认 `<用户目录>\Videos\HiddenMediaExport\<卷标>`，沙箱只允许写工作区时自动回退到工作区 |
| `mode` | `export`（默认）或 `scan`（只列出） |
| `includeVisible` | 连正常可见的媒体一起导出 |
| `extensions` | 覆盖默认扩展名（mp4/mkv/avi/mov/vob/ts/rmvb 等） |
| `overwrite` | 覆盖同名文件，默认自动改名 |
| `keepTree` | 保留隐藏目录层级 |
| `maxFiles` | 最多导出几个文件 |
| `probe` | 默认 true：校验 MP4 明文并读出时长/分辨率 |

## 识别规则

同时解析 ISO 9660 主目录树与 Joliet 目录树：

| 原因 | 含义 |
|---|---|
| `not-in-joliet` | 主目录树有，Joliet 里没有 |
| `joliet-stub` | Joliet 中是同名但大小/位置不符的假条目 |
| `hidden-flag` | 目录记录带隐藏属性 |
| `joliet-hidden-only` | 只在 Joliet 树中被隐藏 |

另外处理两种更隐蔽的手法：

- **目录伪装成文件**：目录位被清掉、标成"隐藏+关联文件"的 2 KB 假条目，实际 extent 仍是目录，插件会继续下钻。
- **大小被 32 位截断**：声明大小为 `2147483647` 时，沿 MP4 盒子链还原真实长度。

## 输出

返回卷信息、隐藏清单、导出结果（大小、MD5、时长、分辨率、编码、是否明文），并在导出目录写 `export-manifest.json`。

导出先写 `.part`，完成才改名；单文件失败只记警告，其余继续。

## 限制

- 仅支持 ISO 9660 / Joliet（CDFS）。纯 UDF、音频 CD、蓝光不支持。
- Windows 读取原始光驱需要管理员权限。
- 多区段（multi-extent）文件只列出不导出。
- 深度校验（时长/分辨率/明文）目前只覆盖 MP4。
- 插件零第三方依赖，不需要联网安装依赖。

## 更新记录

### 0.2.0

- 支持"目录伪装成文件"的光盘结构
- 还原被 32 位截断的 2 GB 以上文件大小
- MP4 明文校验改为逐 NAL 解析，避免把多 NAL 样本误判为加密
- 导出前做目录写入探测，失败时提示并改用可写目录

### 0.1.0

- 首个版本：双树解析、隐藏判定、导出、MP4 校验

## 许可证

MIT，见 [LICENSE](LICENSE)。
