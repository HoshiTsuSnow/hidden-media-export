using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace HiddenMedia
{
    public sealed class MainForm : Form
    {
        Panel _targetPanel;
        Panel _toolbar;
        Panel _statusPanel;
        ComboBox _drives;
        TextBox _path;
        TextBox _outputDir;
        Button _refreshButton;
        Button _browseImage;
        Button _browseOut;
        Button _openButton;
        Button _scanButton;
        Button _exportButton;
        Button _stopButton;
        CheckBox _probeBox;
        Label _hint;
        ListView _list;
        TextBox _details;
        ProgressBar _progress;
        Label _status;
        TextBox _log;
        SplitContainer _split;

        ScanResult _result;
        bool _busy;
        CancellationTokenSource _cts;

        public MainForm() : this(null, true) { }

        public MainForm(string initialOutputDir) : this(initialOutputDir, true) { }

        public MainForm(string initialOutputDir, bool showNotice)
        {
            Text = "隐藏视频导出器";
            ClientSize = new Size(1040, 730);
            MinimumSize = new Size(920, 620);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9F);
            AutoScaleMode = AutoScaleMode.Font;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            BuildUi();
            PopulateDrives();
            string preferredOut = !string.IsNullOrEmpty(initialOutputDir) && initialOutputDir.Trim().Length > 0
                ? initialOutputDir.Trim()
                : Exporter.DefaultOutputDir();
            if (WriteProbe.Check(preferredOut) != null)
            {
                string writable = WriteProbe.FindWritable(preferredOut);
                if (writable != null) preferredOut = writable;
            }
            _outputDir.Text = preferredOut;
            LayoutChrome();
            Log("就绪。选择光驱或镜像后点击“扫描”。");
            if (Integrity.IsRestricted())
            {
                Log("警告：当前以「" + Integrity.LevelText() + "」权限运行，桌面和文档目录可能无法写入。建议导出到 D 盘或视频文件夹，或从资源管理器直接双击运行本程序。");
                if (showNotice)
                {
                    MessageBox.Show(
                        "当前程序以受限权限运行，桌面、文档、视频目录都无法写入。\n\n" +
                        "导出目录已自动设为可写位置：\n" + preferredOut + "\n\n" +
                        "如果想保存到桌面或视频目录，请关闭本程序，改从资源管理器双击运行。",
                        "受限权限提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
        }

        void BuildUi()
        {
            _targetPanel = new Panel();
            _targetPanel.Dock = DockStyle.Top;
            _targetPanel.Height = 96;

            Label targetLabel = new Label();
            targetLabel.Text = "目标";
            targetLabel.SetBounds(14, 14, 42, 22);
            _targetPanel.Controls.Add(targetLabel);

            _drives = new ComboBox();
            _drives.DropDownStyle = ComboBoxStyle.DropDownList;
            _drives.SetBounds(58, 11, 300, 24);
            _drives.SelectedIndexChanged += delegate { SyncDriveToPath(); };
            _targetPanel.Controls.Add(_drives);

            _refreshButton = new Button();
            _refreshButton.Text = "刷新";
            _refreshButton.SetBounds(364, 10, 62, 26);
            _refreshButton.Click += delegate { PopulateDrives(); };
            _targetPanel.Controls.Add(_refreshButton);

            _path = new TextBox();
            _path.SetBounds(436, 11, 420, 24);
            _targetPanel.Controls.Add(_path);

            _browseImage = new Button();
            _browseImage.Text = "镜像...";
            _browseImage.SetBounds(864, 10, 76, 26);
            _browseImage.Click += delegate { BrowseImage(); };
            _targetPanel.Controls.Add(_browseImage);

            Label outLabel = new Label();
            outLabel.Text = "导出到";
            outLabel.SetBounds(14, 54, 42, 22);
            _targetPanel.Controls.Add(outLabel);

            _outputDir = new TextBox();
            _outputDir.SetBounds(58, 51, 700, 24);
            _targetPanel.Controls.Add(_outputDir);

            _browseOut = new Button();
            _browseOut.Text = "浏览";
            _browseOut.SetBounds(766, 50, 62, 26);
            _browseOut.Click += delegate { BrowseOutput(); };
            _targetPanel.Controls.Add(_browseOut);

            _openButton = new Button();
            _openButton.Text = "打开";
            _openButton.SetBounds(836, 50, 60, 26);
            _openButton.Click += delegate { OpenOutputFolder(); };
            _targetPanel.Controls.Add(_openButton);

            _toolbar = new Panel();
            _toolbar.Dock = DockStyle.Top;
            _toolbar.Height = 48;

            _scanButton = new Button();
            _scanButton.Text = "扫描";
            _scanButton.SetBounds(14, 8, 96, 30);
            _scanButton.Click += delegate { ScanAsync(); };
            _toolbar.Controls.Add(_scanButton);

            _exportButton = new Button();
            _exportButton.Text = "导出选中";
            _exportButton.SetBounds(118, 8, 112, 30);
            _exportButton.Enabled = false;
            _exportButton.Click += delegate { ExportAsync(); };
            _toolbar.Controls.Add(_exportButton);

            _stopButton = new Button();
            _stopButton.Text = "停止";
            _stopButton.SetBounds(238, 8, 72, 30);
            _stopButton.Enabled = false;
            _stopButton.Click += delegate { StopWork(); };
            _toolbar.Controls.Add(_stopButton);

            _probeBox = new CheckBox();
            _probeBox.Text = "校验 MP4 是否明文可播（更慢）";
            _probeBox.SetBounds(326, 13, 300, 22);
            _probeBox.Checked = true;
            _toolbar.Controls.Add(_probeBox);

            _hint = new Label();
            _hint.Text = "勾选要导出的文件，双击可定位已导出文件";
            _hint.ForeColor = SystemColors.GrayText;
            _hint.SetBounds(664, 14, 360, 20);
            _toolbar.Controls.Add(_hint);

            _split = new SplitContainer();
            _split.Dock = DockStyle.Fill;
            _split.Orientation = Orientation.Vertical;
            _split.SplitterDistance = 720;

            _list = new ListView();
            _list.Dock = DockStyle.Fill;
            _list.View = View.Details;
            _list.FullRowSelect = true;
            _list.CheckBoxes = true;
            _list.HideSelection = false;
            _list.Columns.Add("文件", 340);
            _list.Columns.Add("大小", 88, HorizontalAlignment.Right);
            _list.Columns.Add("状态", 76);
            _list.Columns.Add("隐藏原因", 150);
            _list.Columns.Add("扇区", 78, HorizontalAlignment.Right);
            _list.SelectedIndexChanged += delegate { ShowDetails(); };
            _list.ItemChecked += delegate { UpdateExportButton(); };
            _list.DoubleClick += delegate { LocateSelected(); };
            _split.Panel1.Controls.Add(_list);

            _details = new TextBox();
            _details.Dock = DockStyle.Fill;
            _details.Multiline = true;
            _details.ReadOnly = true;
            _details.ScrollBars = ScrollBars.Vertical;
            _details.BackColor = SystemColors.Window;
            _details.Font = new Font("Consolas", 9F);
            _split.Panel2.Controls.Add(_details);

            _statusPanel = new Panel();
            _statusPanel.Dock = DockStyle.Bottom;
            _statusPanel.Height = 46;

            _progress = new ProgressBar();
            _progress.SetBounds(14, 10, 760, 18);
            _statusPanel.Controls.Add(_progress);

            _status = new Label();
            _status.Text = "空闲";
            _status.SetBounds(790, 10, 236, 20);
            _statusPanel.Controls.Add(_status);

            Panel logPanel = new Panel();
            logPanel.Dock = DockStyle.Bottom;
            logPanel.Height = 132;
            logPanel.Padding = new Padding(12, 4, 12, 8);

            _log = new TextBox();
            _log.Dock = DockStyle.Fill;
            _log.Multiline = true;
            _log.ReadOnly = true;
            _log.ScrollBars = ScrollBars.Vertical;
            _log.BackColor = SystemColors.Window;
            logPanel.Controls.Add(_log);

            Controls.Add(_split);
            Controls.Add(_statusPanel);
            Controls.Add(logPanel);
            Controls.Add(_toolbar);
            Controls.Add(_targetPanel);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutChrome();
        }

        /// <summary>
        /// Place the right-aligned controls from the current width.
        /// Anchoring was unreliable while the panels had no final size, so the
        /// chrome is positioned explicitly on every resize instead.
        /// </summary>
        void LayoutChrome()
        {
            if (_targetPanel == null) return;
            int width = _targetPanel.ClientSize.Width;
            if (width <= 0) return;

            const int margin = 14;
            const int gap = 8;
            int browseImageWidth = _browseImage.Width;
            _browseImage.Left = width - margin - browseImageWidth;
            int pathLeft = 436;
            int pathWidth = _browseImage.Left - gap - pathLeft;
            _path.Left = pathLeft;
            _path.Width = Math.Max(120, pathWidth);

            int openWidth = _openButton.Width;
            _openButton.Left = width - margin - openWidth;
            _browseOut.Left = _openButton.Left - gap - _browseOut.Width;
            int outputLeft = 58;
            _outputDir.Left = outputLeft;
            _outputDir.Width = Math.Max(120, _browseOut.Left - gap - outputLeft);

            int toolbarWidth = _toolbar.ClientSize.Width;
            if (toolbarWidth > 0)
            {
                _hint.Left = Math.Max(650, toolbarWidth - margin - _hint.Width);
                _hint.Visible = _hint.Left > 660;
            }

            int statusWidth = _statusPanel.ClientSize.Width;
            if (statusWidth > 0)
            {
                _status.Left = statusWidth - margin - _status.Width;
                _progress.Left = margin;
                _progress.Width = Math.Max(120, _status.Left - gap - margin);
            }

            if (_split != null && _split.Width > 0)
            {
                int max = _split.Width - 260;
                if (max < 320) max = 320;
                if (_split.SplitterDistance > max) _split.SplitterDistance = max;
                if (_split.SplitterDistance < 320) _split.SplitterDistance = Math.Min(320, max);
            }
        }

        void PopulateDrives()
        {
            _drives.Items.Clear();
            List<string> letters = new List<string>();
            try
            {
                DriveInfo[] all = DriveInfo.GetDrives();
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i].DriveType != DriveType.CDRom) continue;
                    letters.Add(all[i].Name);
                }
            }
            catch { }
            if (letters.Count == 0)
            {
                _drives.Items.Add(new DriveChoice("（未检测到光驱，请选择镜像）", ""));
                _drives.SelectedIndex = 0;
                return;
            }
            for (int i = 0; i < letters.Count; i++)
                _drives.Items.Add(new DriveChoice(letters[i], letters[i]));
            _drives.SelectedIndex = 0;
            RefreshDriveLabels(letters);
        }

        /// <summary>
        /// Volume labels need the drive to spin up, which can block for seconds
        /// when the disc is busy; read them off the UI thread and fill them in.
        /// </summary>
        async void RefreshDriveLabels(List<string> letters)
        {
            List<KeyValuePair<string, string>> labels = await Task.Run(delegate
            {
                List<KeyValuePair<string, string>> found = new List<KeyValuePair<string, string>>();
                for (int i = 0; i < letters.Count; i++)
                {
                    string label = "";
                    try
                    {
                        DriveInfo drive = new DriveInfo(letters[i]);
                        if (drive.IsReady) label = drive.VolumeLabel;
                    }
                    catch { }
                    found.Add(new KeyValuePair<string, string>(letters[i], label));
                }
                return found;
            });
            if (IsDisposed) return;
            int selected = _drives.SelectedIndex;
            for (int i = 0; i < labels.Count; i++)
            {
                for (int k = 0; k < _drives.Items.Count; k++)
                {
                    DriveChoice choice = _drives.Items[k] as DriveChoice;
                    if (choice == null || choice.Path != labels[i].Key) continue;
                    choice.Text = labels[i].Key + (labels[i].Value.Length > 0 ? "  " + labels[i].Value : "");
                    break;
                }
            }
            _drives.SelectedIndex = selected;
        }

        sealed class DriveChoice
        {
            public string Text;
            public readonly string Path;
            public DriveChoice(string text, string path) { Text = text; Path = path; }
            public override string ToString() { return Text; }
        }

        void SyncDriveToPath()
        {
            DriveChoice choice = _drives.SelectedItem as DriveChoice;
            if (choice != null && choice.Path.Length > 0) _path.Text = choice.Path;
        }

        void BrowseImage()
        {
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Title = "选择 ISO 镜像";
                dialog.Filter = "光盘镜像 (*.iso;*.img;*.bin;*.nrg;*.mdf)|*.iso;*.img;*.bin;*.nrg;*.mdf|所有文件 (*.*)|*.*";
                if (dialog.ShowDialog(this) == DialogResult.OK) _path.Text = dialog.FileName;
            }
        }

        void BrowseOutput()
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.Description = "选择导出目录";
                if (dialog.ShowDialog(this) == DialogResult.OK) _outputDir.Text = dialog.SelectedPath;
            }
        }

        string CurrentTarget()
        {
            string typed = _path.Text.Trim();
            if (typed.Length > 0) return typed;
            DriveChoice choice = _drives.SelectedItem as DriveChoice;
            if (choice != null && choice.Path.Length > 0) return choice.Path;
            return "";
        }

        async void ScanAsync()
        {
            if (_busy) return;
            string target = CurrentTarget();
            if (target.Length == 0)
            {
                MessageBox.Show(this, "请先选择光驱或镜像。", "缺少目标", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            SetBusy(true, "正在扫描…");
            _list.Items.Clear();
            _details.Text = "";
            _result = null;
            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;
            Log("扫描 " + target);
            Stopwatch watch = Stopwatch.StartNew();
            try
            {
                ScanResult result = await Task.Run(delegate
                {
                    token.ThrowIfCancellationRequested();
                    return Scanner.Scan(target, null);
                }, token);
                _result = result;
                FillList(result);
                watch.Stop();
                Log(string.Format(CultureInfo.InvariantCulture,
                    "完成：{0} 个媒体文件，隐藏 {1}，可见 {2}，用时 {3:0.0} 秒",
                    result.Items.Count, result.HiddenCount, result.VisibleCount, watch.Elapsed.TotalSeconds));
                _status.Text = string.Format("隐藏 {0} / 共 {1}", result.HiddenCount, result.Items.Count);
                if (result.HiddenCount == 0)
                    Log("没有发现隐藏媒体。若视频在资源管理器中本来可见，请直接勾选可见项导出。");
            }
            catch (OperationCanceledException)
            {
                Log("扫描已取消。");
            }
            catch (Exception error)
            {
                Log("扫描失败：" + error.Message);
                MessageBox.Show(this, error.Message, "扫描失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                SetBusy(false, "空闲");
            }
        }

        void FillList(ScanResult result)
        {
            _list.BeginUpdate();
            try
            {
                _list.Items.Clear();
                for (int i = 0; i < result.Items.Count; i++)
                {
                    MediaItem item = result.Items[i];
                    ListViewItem row = new ListViewItem(item.Name);
                    row.SubItems.Add(Scanner.FormatBytes(item.Size));
                    row.SubItems.Add(item.Hidden ? "隐藏" : "可见");
                    row.SubItems.Add(Scanner.ReasonText(item.Reason));
                    row.SubItems.Add(item.Extent.ToString(CultureInfo.InvariantCulture));
                    row.Tag = item;
                    row.Checked = item.Hidden;
                    if (!item.Hidden) row.ForeColor = SystemColors.GrayText;
                    _list.Items.Add(row);
                }
            }
            finally
            {
                _list.EndUpdate();
            }
            if (_list.Items.Count > 0) _list.Items[0].Selected = true;
            UpdateExportButton();
        }

        List<MediaItem> CheckedItems()
        {
            List<MediaItem> items = new List<MediaItem>();
            for (int i = 0; i < _list.Items.Count; i++)
            {
                if (!_list.Items[i].Checked) continue;
                MediaItem item = _list.Items[i].Tag as MediaItem;
                if (item != null) items.Add(item);
            }
            return items;
        }

        void UpdateExportButton()
        {
            _exportButton.Enabled = !_busy && _list.Items.Count > 0 && CheckedItems().Count > 0;
        }

        async void ExportAsync()
        {
            if (_busy || _result == null) return;
            List<MediaItem> items = CheckedItems();
            if (items.Count == 0)
            {
                MessageBox.Show(this, "请先勾选要导出的文件。", "未选择文件", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string outputDir = _outputDir.Text.Trim();
            if (outputDir.Length == 0) outputDir = Exporter.DefaultOutputDir();
            string dirError = WriteProbe.Check(outputDir);
            if (dirError != null)
            {
                string fallback = WriteProbe.FindWritable(outputDir);
                if (fallback == null)
                {
                    MessageBox.Show(this,
                        "无法写入导出目录，也没有找到可写的备用位置。\n\n" + outputDir + "\n\n" + dirError + WriteProbe.Hint(),
                        "目录不可写", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                string note = Integrity.IsRestricted()
                    ? "\n\n当前程序以受限权限运行，桌面、文档、视频目录都不可写。\n如需导出到这些位置，请关闭后从资源管理器双击运行本程序。"
                    : "\n\n可能是“受控文件夹访问”或杀毒软件拦截，也可能是目录只读。";
                DialogResult go = MessageBox.Show(this,
                    "无法写入导出目录：\n" + outputDir + "\n\n原因：" + dirError + note +
                    "\n\n已自动改用可写目录：\n" + fallback + "\n\n是否继续导出到该目录？",
                    "改用可写目录", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
                if (go != DialogResult.OK) return;
                outputDir = fallback;
                _outputDir.Text = fallback;
                Log("导出目录不可写（" + dirError + "），已改用 " + fallback);
            }

            long totalBytes = 0;
            for (int i = 0; i < items.Count; i++) totalBytes += items[i].Size;

            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;
            SetBusy(true, "正在导出…");
            _progress.Value = 0;
            _progress.Maximum = 1000;
            Stopwatch watch = Stopwatch.StartNew();
            Log(string.Format("开始导出 {0} 个文件到 {1}", items.Count, outputDir));

            DateTime lastReport = DateTime.MinValue;
            IProgress<int> progress = new Progress<int>(delegate (int permille)
            {
                if (permille < 0) permille = 0;
                if (permille > 1000) permille = 1000;
                _progress.Value = permille;
            });

            try
            {
                ScanResult snapshot = _result;
                string target = snapshot.Target;
                int blockSize = snapshot.Volume.BlockSize;
                bool probe = _probeBox.Checked;
                await Task.Run(delegate
                {
                    using (DiscSource source = DiscSource.Open(target))
                    {
                        Exporter.ProgressHandler handler = delegate (int fileIndex, int fileCount, long done, long fileTotal, string name)
                        {
                            long completed = 0;
                            for (int i = 0; i < fileIndex; i++) completed += items[i].Size;
                            completed += done;
                            int permille = totalBytes > 0 ? (int)(completed * 1000L / totalBytes) : 0;
                            if (DateTime.UtcNow - lastReport > TimeSpan.FromMilliseconds(120) || done >= fileTotal)
                            {
                                lastReport = DateTime.UtcNow;
                                progress.Report(permille);
                            }
                        };
                        Exporter.Export(source, blockSize, items, outputDir, false, probe, token, handler);
                    }
                }, token);
                watch.Stop();
                int ok = 0;
                int failed = 0;
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i].Error.Length > 0)
                    {
                        failed++;
                        Log("失败 " + items[i].Name + "：" + items[i].Error);
                    }
                    else
                    {
                        ok++;
                        Log("完成 " + items[i].Dest + " (" + Scanner.FormatBytes(items[i].Bytes) + ")");
                    }
                }
                RefreshRows();
                Log(string.Format("导出结束：成功 {0}，失败 {1}，用时 {2:0.0} 秒", ok, failed, watch.Elapsed.TotalSeconds));
                _progress.Value = 1000;
                _status.Text = string.Format("成功 {0} / 失败 {1}", ok, failed);
                if (failed == 0)
                {
                    DialogResult open = MessageBox.Show(this, "导出完成，共 " + ok + " 个文件。\n\n现在打开导出目录吗？",
                        "完成", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                    if (open == DialogResult.Yes) OpenOutputFolder();
                }
                else
                {
                    string extra = failed == items.Count
                        ? "\n\n全部文件都失败了，多半是目标目录不可写。请点“浏览”换一个可写目录后重试。"
                        : "";
                    MessageBox.Show(this, "导出失败 " + failed + " 个，成功 " + ok + " 个，详情见下方日志。" + extra + WriteProbe.Hint(),
                        "导出未完成", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (OperationCanceledException)
            {
                Log("导出已停止；已完成的文件保留在导出目录。");
                _status.Text = "已停止";
            }
            catch (Exception error)
            {
                string extra = error is UnauthorizedAccessException ? WriteProbe.Hint() : "";
                Log("导出失败：" + error.Message);
                MessageBox.Show(this, error.Message + extra, "导出失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                SetBusy(false, "空闲");
                RefreshRows();
            }
        }

        void RefreshRows()
        {
            for (int i = 0; i < _list.Items.Count; i++)
            {
                MediaItem item = _list.Items[i].Tag as MediaItem;
                if (item == null) continue;
                if (item.Error.Length > 0) _list.Items[i].SubItems[2].Text = "失败";
                else if (item.Dest.Length > 0) _list.Items[i].SubItems[2].Text = "已导出";
            }
        }

        void StopWork()
        {
            if (_cts != null)
            {
                try { _cts.Cancel(); } catch { }
                Log("正在停止…");
            }
        }

        void ShowDetails()
        {
            if (_list.SelectedItems.Count == 0)
            {
                _details.Text = "";
                return;
            }
            MediaItem item = _list.SelectedItems[0].Tag as MediaItem;
            if (item == null) return;
            List<string> lines = new List<string>();
            lines.Add("文件  " + item.Name);
            lines.Add("大小  " + Scanner.FormatBytes(item.Size) + "  (" + item.Size.ToString("N0", CultureInfo.InvariantCulture) + " 字节)");
            lines.Add("状态  " + (item.Hidden ? "隐藏" : "可见"));
            lines.Add("原因  " + Scanner.ReasonText(item.Reason));
            lines.Add("扇区  " + item.Extent.ToString(CultureInfo.InvariantCulture));
            lines.Add("路径  " + item.Path);
            if (item.Dest.Length > 0)
            {
                lines.Add("");
                lines.Add("已导出到");
                lines.Add("  " + item.Dest);
                lines.Add("MD5   " + item.Md5);
            }
            if (item.Probe != null)
            {
                ProbeResult probe = item.Probe;
                lines.Add("");
                lines.Add("媒体信息");
                lines.Add("  容器  " + probe.Container);
                if (probe.DurationSec > 0) lines.Add("  时长  " + Scanner.FormatDuration(probe.DurationSec));
                if (probe.Width > 0) lines.Add("  画面  " + probe.Width + "x" + probe.Height);
                if (probe.Codec.Length > 0) lines.Add("  视频  " + probe.Codec);
                if (probe.AudioCodec.Length > 0) lines.Add("  音频  " + probe.AudioCodec);
                if (probe.Plaintext.HasValue)
                    lines.Add("  码流  " + (probe.Plaintext.Value ? "明文，可直接播放" : "结构异常，可能被加密"));
            }
            if (item.Error.Length > 0)
            {
                lines.Add("");
                lines.Add("上次导出错误");
                lines.Add("  " + item.Error);
            }
            _details.Text = string.Join("\r\n", lines.ToArray());
        }

        void LocateSelected()
        {
            if (_list.SelectedItems.Count == 0) return;
            MediaItem item = _list.SelectedItems[0].Tag as MediaItem;
            if (item == null || item.Dest.Length == 0) return;
            if (!File.Exists(item.Dest)) return;
            try { Process.Start("explorer.exe", "/select,\"" + item.Dest + "\""); } catch { }
        }

        void OpenOutputFolder()
        {
            string dir = _outputDir.Text.Trim();
            if (dir.Length == 0) dir = Exporter.DefaultOutputDir();
            try
            {
                Directory.CreateDirectory(dir);
                Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, "无法打开目录", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void SetBusy(bool busy, string status)
        {
            _busy = busy;
            _scanButton.Enabled = !busy;
            _stopButton.Enabled = busy;
            _drives.Enabled = !busy;
            _path.Enabled = !busy;
            _outputDir.Enabled = !busy;
            if (!busy) _progress.Value = 0;
            if (status != null) _status.Text = status;
            UpdateExportButton();
        }

        void Log(string message)
        {
            string line = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + message + "\r\n";
            _log.AppendText(line);
        }
    }
}
