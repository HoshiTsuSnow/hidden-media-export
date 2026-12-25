using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace HiddenMedia
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length >= 3 && args[0] == "--selftest")
                return RunScan(args[1], args[2]);
            if (args.Length >= 4 && args[0] == "--export")
                return RunExport(args[1], args[2], args[3], args.Length >= 5 ? args[4] : "0");
            if (args.Length >= 2 && args[0] == "--uicheck")
                return RunUiCheck(args[1]);
            if (args.Length >= 3 && args[0] == "--writetest")
                return RunWriteTest(args[1], args[2]);
            if (args.Length >= 3 && args[0] == "--probe")
                return RunProbe(args[1], args[2]);

            string initialOutput = null;
            for (int i = 0; i + 1 < args.Length; i++)
                if (args[i] == "--output") initialOutput = args[i + 1];

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(initialOutput));
            return 0;
        }

        static int RunProbe(string filePath, string reportPath)
        {
            StringBuilder report = new StringBuilder();
            try
            {
                using (FileStream stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024))
                {
                    long size = stream.Length;
                    MediaProbe.ReadFunc reader = delegate (long offset, int length)
                    {
                        byte[] buffer = new byte[length];
                        stream.Seek(offset, SeekOrigin.Begin);
                        int filled = 0;
                        while (filled < length)
                        {
                            int read = stream.Read(buffer, filled, length - filled);
                            if (read <= 0) break;
                            filled += read;
                        }
                        if (filled == length) return buffer;
                        byte[] shorter = new byte[filled];
                        Array.Copy(buffer, shorter, filled);
                        return shorter;
                    };
                    ProbeResult probe = MediaProbe.Probe(reader, size);
                    report.AppendLine("FILE " + filePath);
                    report.AppendLine("SIZE " + size.ToString(CultureInfo.InvariantCulture));
                    report.AppendLine("CONTAINER " + probe.Container);
                    report.AppendLine("DURATION " + probe.DurationSec.ToString("0.###", CultureInfo.InvariantCulture));
                    report.AppendLine("VIDEO " + probe.Codec + " " + probe.Width + "x" + probe.Height);
                    report.AppendLine("AUDIO " + probe.AudioCodec);
                    report.AppendLine("PLAINTEXT " + (probe.Plaintext.HasValue ? (probe.Plaintext.Value ? "1" : "0") : "?"));
                    report.AppendLine("DETAIL " + probe.Detail);
                }
                File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(false));
                return 0;
            }
            catch (Exception error)
            {
                report.AppendLine("ERROR " + error.Message);
                try { File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(false)); } catch { }
                return 1;
            }
        }

        static int RunWriteTest(string directory, string reportPath)
        {
            StringBuilder report = new StringBuilder();
            try
            {
                report.AppendLine("LEVEL " + Integrity.LevelText() + " 0x" + Integrity.Level().ToString("X"));
                report.AppendLine("DEBUG " + Integrity.DebugInfo());
                string error = WriteProbe.Check(directory);
                report.AppendLine("CHECK " + directory + "\t" + (error == null ? "OK" : error));
                string fallback = WriteProbe.FindWritable(directory);
                report.AppendLine("FALLBACK " + (fallback == null ? "(none)" : fallback));
                report.AppendLine("HINT " + WriteProbe.Hint().Replace("\r", " ").Replace("\n", " "));
                File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(false));
                return 0;
            }
            catch (Exception error)
            {
                report.AppendLine("ERROR " + error);
                try { File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(false)); } catch { }
                return 1;
            }
        }

        static int RunUiCheck(string reportPath)
        {
            StringBuilder report = new StringBuilder();
            try
            {
                using (MainForm form = new MainForm(null, false))
                {
                    form.CreateControl();
                    report.AppendLine("TITLE " + form.Text);
                    report.AppendLine("SIZE " + form.Width + "x" + form.Height);
                    DumpControls(form, 0, report);
                }
                File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(false));
                return 0;
            }
            catch (Exception error)
            {
                report.AppendLine("ERROR " + error);
                try { File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(false)); } catch { }
                return 1;
            }
        }

        static void DumpControls(Control parent, int depth, StringBuilder report)
        {
            for (int i = 0; i < parent.Controls.Count; i++)
            {
                Control control = parent.Controls[i];
                string text = control.Text;
                if (text.Length > 120) text = text.Substring(0, 120) + "…";
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0}{1}\t{2}\t{3},{4} {5}x{6}\t{7}",
                    new string(' ', depth * 2), control.GetType().Name, control.Dock, control.Left, control.Top,
                    control.Width, control.Height, text.Replace("\r", " ").Replace("\n", " ")));
                DumpControls(control, depth + 1, report);
            }
        }

        static int RunScan(string target, string reportPath)
        {
            StringBuilder report = new StringBuilder();
            try
            {
                ScanResult result = Scanner.Scan(target, null);
                report.AppendLine("TARGET " + result.Target);
                report.AppendLine("LABEL " + result.Volume.VolumeId);
                report.AppendLine("BLOCK " + result.Volume.BlockSize.ToString(CultureInfo.InvariantCulture));
                report.AppendLine("BYTES " + result.Volume.Bytes.ToString(CultureInfo.InvariantCulture));
                report.AppendLine("JOLIET " + (result.Volume.HasJoliet ? "1" : "0"));
                report.AppendLine("MEDIA " + result.Items.Count.ToString(CultureInfo.InvariantCulture));
                report.AppendLine("HIDDEN " + result.HiddenCount.ToString(CultureInfo.InvariantCulture));
                report.AppendLine("VISIBLE " + result.VisibleCount.ToString(CultureInfo.InvariantCulture));
                for (int i = 0; i < result.Items.Count; i++)
                {
                    MediaItem item = result.Items[i];
                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "ITEM\t{0}\t{1}\t{2}\t{3}", item.Name, item.Size, item.Reason, item.Path));
                }
                File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(false));
                return 0;
            }
            catch (Exception error)
            {
                report.AppendLine("ERROR " + error.Message);
                try { File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(false)); } catch { }
                return 1;
            }
        }

        static int RunExport(string target, string outputDir, string reportPath, string maxFilesText)
        {
            StringBuilder report = new StringBuilder();
            try
            {
                int maxFiles = 0;
                int.TryParse(maxFilesText, NumberStyles.Integer, CultureInfo.InvariantCulture, out maxFiles);
                ScanResult scan = Scanner.Scan(target, null);
                List<MediaItem> items = new List<MediaItem>();
                for (int i = 0; i < scan.Items.Count; i++)
                {
                    if (!scan.Items[i].Hidden) continue;
                    items.Add(scan.Items[i]);
                    if (maxFiles > 0 && items.Count >= maxFiles) break;
                }
                report.AppendLine("TARGET " + scan.Target);
                report.AppendLine("SELECTED " + items.Count.ToString(CultureInfo.InvariantCulture));
                using (DiscSource source = DiscSource.Open(scan.Target))
                {
                    Exporter.Export(source, scan.Volume.BlockSize, items, outputDir, false, true,
                        CancellationToken.None, null);
                }
                int ok = 0;
                int failed = 0;
                for (int i = 0; i < items.Count; i++)
                {
                    MediaItem item = items[i];
                    if (item.Error.Length > 0)
                    {
                        failed++;
                        report.AppendLine("FAILED\t" + item.Name + "\t" + item.Error);
                        continue;
                    }
                    ok++;
                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "EXPORTED\t{0}\t{1}\t{2}\t{3}\t{4}\t{5}\t{6}",
                        item.Dest,
                        item.Size,
                        item.Md5,
                        item.Probe != null ? item.Probe.Container : "",
                        item.Probe != null ? item.Probe.DurationSec.ToString("0.###", CultureInfo.InvariantCulture) : "",
                        item.Probe != null ? item.Probe.Width + "x" + item.Probe.Height : "",
                        item.Probe != null && item.Probe.Plaintext.HasValue ? (item.Probe.Plaintext.Value ? "plaintext" : "suspicious") : "unknown"));
                }
                report.AppendLine("OK " + ok.ToString(CultureInfo.InvariantCulture));
                report.AppendLine("FAILED_COUNT " + failed.ToString(CultureInfo.InvariantCulture));
                File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(false));
                return 0;
            }
            catch (Exception error)
            {
                report.AppendLine("ERROR " + error.Message);
                try { File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(false)); } catch { }
                return 1;
            }
        }
    }
}
