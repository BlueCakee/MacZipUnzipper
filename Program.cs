using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace MacZipUnzipper
{
    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static int Main(string[] args)
        {
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--headless", StringComparison.OrdinalIgnoreCase))
            {
                return RunHeadless(args);
            }

            try
            {
                SetProcessDPIAware();
            }
            catch
            {
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(args));
            return 0;
        }

        private static int RunHeadless(string[] args)
        {
            string inputPath = args[1];
            string outputBase = args.Length >= 3 ? args[2] : null;
            List<string> zips = MacZipExtractor.CollectZipFiles(new string[] { inputPath });
            int failures = 0;

            foreach (string zip in zips)
            {
                ExtractResult res = MacZipExtractor.Extract(zip, outputBase);
                if (res.Success)
                {
                    Console.WriteLine("OK|" + Path.GetFileName(zip) + "|" + res.FileCount + "|" + res.EncodingName + "|" + res.OutputDir);
                }
                else
                {
                    failures++;
                    Console.WriteLine("FAIL|" + Path.GetFileName(zip) + "|" + res.ErrorMessage);
                }
            }

            return failures == 0 ? 0 : 1;
        }
    }

    internal sealed class ExtractResult
    {
        public string ZipPath { get; set; }
        public bool Success { get; set; }
        public int FileCount { get; set; }
        public int SkippedJunkCount { get; set; }
        public string EncodingName { get; set; }
        public string OutputDir { get; set; }
        public string ErrorMessage { get; set; }
    }

    internal static class MacZipExtractor
    {
        private static readonly HashSet<string> ReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        private static readonly char[] InvalidFileNameChars = new char[]
        {
            '<', '>', ':', '"', '/', '\\', '|', '?', '*'
        };

        public static List<string> CollectZipFiles(IEnumerable<string> inputPaths)
        {
            List<string> result = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (inputPaths == null)
            {
                return result;
            }

            foreach (string rawPath in inputPaths)
            {
                if (string.IsNullOrWhiteSpace(rawPath))
                {
                    continue;
                }

                string path = rawPath.Trim();
                if (File.Exists(path))
                {
                    if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        string full = Path.GetFullPath(path);
                        if (seen.Add(full))
                        {
                            result.Add(full);
                        }
                    }
                }
                else if (Directory.Exists(path))
                {
                    try
                    {
                        string[] files = Directory.GetFiles(path, "*.zip", SearchOption.AllDirectories);
                        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                        foreach (string file in files)
                        {
                            string full = Path.GetFullPath(file);
                            if (seen.Add(full))
                            {
                                result.Add(full);
                            }
                        }
                    }
                    catch
                    {
                    }
                }
            }

            return result;
        }

        public static ExtractResult Extract(string zipPath, string customOutputBaseDir)
        {
            ExtractResult result = new ExtractResult
            {
                ZipPath = zipPath,
                Success = false
            };

            try
            {
                if (!File.Exists(zipPath))
                {
                    result.ErrorMessage = "文件不存在";
                    return result;
                }

                string encodingName;
                Encoding encoding = DetectEncoding(zipPath, out encodingName);
                result.EncodingName = encodingName;

                using (FileStream fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (ZipArchive archive = new ZipArchive(fs, ZipArchiveMode.Read, false, encoding))
                {
                    List<KeyValuePair<ZipArchiveEntry, string[]>> validEntries = new List<KeyValuePair<ZipArchiveEntry, string[]>>();
                    int junkCount = 0;

                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        string[] rawSegments = SplitEntryPath(entry.FullName);
                        if (IsMacJunk(rawSegments))
                        {
                            junkCount++;
                            continue;
                        }

                        string[] cleanSegments = new string[rawSegments.Length];
                        for (int i = 0; i < rawSegments.Length; i++)
                        {
                            cleanSegments[i] = SanitizeSegment(rawSegments[i]);
                        }

                        validEntries.Add(new KeyValuePair<ZipArchiveEntry, string[]>(entry, cleanSegments));
                    }

                    result.SkippedJunkCount = junkCount;

                    if (validEntries.Count == 0)
                    {
                        result.ErrorMessage = "压缩包内没有可解压的有效文件";
                        return result;
                    }

                    bool stripTopLevel = false;
                    string singleTopLevel = null;
                    bool allInSingleFolder = true;

                    foreach (KeyValuePair<ZipArchiveEntry, string[]> item in validEntries)
                    {
                        string[] segs = item.Value;
                        bool isDir = IsDirectoryEntry(item.Key);
                        if (segs.Length == 1 && !isDir)
                        {
                            allInSingleFolder = false;
                            break;
                        }

                        if (singleTopLevel == null)
                        {
                            singleTopLevel = segs[0];
                        }
                        else if (!string.Equals(singleTopLevel, segs[0], StringComparison.OrdinalIgnoreCase))
                        {
                            allInSingleFolder = false;
                            break;
                        }
                    }

                    string folderBaseName;
                    if (allInSingleFolder && !string.IsNullOrEmpty(singleTopLevel))
                    {
                        stripTopLevel = true;
                        folderBaseName = singleTopLevel;
                    }
                    else
                    {
                        folderBaseName = SanitizeSegment(Path.GetFileNameWithoutExtension(zipPath));
                    }

                    string parentDir = !string.IsNullOrEmpty(customOutputBaseDir)
                        ? customOutputBaseDir
                        : Path.GetDirectoryName(Path.GetFullPath(zipPath));

                    Directory.CreateDirectory(parentDir);
                    string targetDir = GetUniqueDirectoryPath(parentDir, folderBaseName);
                    Directory.CreateDirectory(targetDir);

                    string fullTargetRoot = Path.GetFullPath(targetDir);
                    if (!fullTargetRoot.EndsWith(Path.DirectorySeparatorChar.ToString()))
                    {
                        fullTargetRoot += Path.DirectorySeparatorChar;
                    }

                    int extractedFiles = 0;

                    foreach (KeyValuePair<ZipArchiveEntry, string[]> item in validEntries)
                    {
                        ZipArchiveEntry entry = item.Key;
                        string[] segs = item.Value;
                        int startIndex = stripTopLevel ? 1 : 0;

                        if (startIndex >= segs.Length)
                        {
                            continue;
                        }

                        string relPath = segs[startIndex];
                        for (int i = startIndex + 1; i < segs.Length; i++)
                        {
                            relPath = Path.Combine(relPath, segs[i]);
                        }

                        string destPath = Path.GetFullPath(Path.Combine(targetDir, relPath));
                        if (!destPath.StartsWith(fullTargetRoot, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidOperationException("检测到不安全的压缩包路径: " + entry.FullName);
                        }

                        if (IsDirectoryEntry(entry))
                        {
                            Directory.CreateDirectory(destPath);
                        }
                        else
                        {
                            string destParent = Path.GetDirectoryName(destPath);
                            if (!string.IsNullOrEmpty(destParent))
                            {
                                Directory.CreateDirectory(destParent);
                            }

                            using (Stream src = entry.Open())
                            using (FileStream dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
                            {
                                src.CopyTo(dst);
                            }

                            try
                            {
                                DateTime dt = entry.LastWriteTime.LocalDateTime;
                                if (dt.Year >= 1980 && dt.Year <= 2100)
                                {
                                    File.SetLastWriteTime(destPath, dt);
                                }
                            }
                            catch
                            {
                            }

                            extractedFiles++;
                        }
                    }

                    result.Success = true;
                    result.FileCount = extractedFiles;
                    result.OutputDir = targetDir;
                    return result;
                }
            }
            catch (InvalidDataException ex)
            {
                result.ErrorMessage = "压缩包损坏或不支持的格式 (" + ex.Message + ")";
                return result;
            }
            catch (Exception ex)
            {
                result.ErrorMessage = ex.Message;
                return result;
            }
        }

        private static Encoding DetectEncoding(string zipPath, out string encodingName)
        {
            Encoding strictUtf8 = new UTF8Encoding(false, true);
            if (TryEncoding(zipPath, strictUtf8))
            {
                encodingName = "UTF-8";
                return strictUtf8;
            }

            try
            {
                Encoding strictGbk = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                if (TryEncoding(zipPath, strictGbk))
                {
                    encodingName = "GBK";
                    return Encoding.GetEncoding(936);
                }
            }
            catch
            {
            }

            encodingName = "默认";
            return Encoding.Default;
        }

        private static bool TryEncoding(string zipPath, Encoding encoding)
        {
            try
            {
                using (FileStream fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (ZipArchive archive = new ZipArchive(fs, ZipArchiveMode.Read, false, encoding))
                {
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        string name = entry.FullName;
                        if (name.IndexOf('\uFFFD') >= 0)
                        {
                            return false;
                        }
                    }
                }
                return true;
            }
            catch (DecoderFallbackException)
            {
                return false;
            }
        }

        private static string[] SplitEntryPath(string fullName)
        {
            if (string.IsNullOrEmpty(fullName))
            {
                return new string[0];
            }

            string normalized = fullName.Replace('\\', '/');
            string[] raw = normalized.Split(new char[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            List<string> list = new List<string>(raw.Length);
            foreach (string part in raw)
            {
                if (part == ".")
                {
                    continue;
                }
                list.Add(part);
            }
            return list.ToArray();
        }

        private static bool IsMacJunk(string[] segments)
        {
            if (segments == null || segments.Length == 0)
            {
                return true;
            }

            if (string.Equals(segments[0], "__MACOSX", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            string leaf = segments[segments.Length - 1];
            if (leaf.StartsWith("._", StringComparison.Ordinal))
            {
                return true;
            }

            if (string.Equals(leaf, ".DS_Store", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        private static bool IsDirectoryEntry(ZipArchiveEntry entry)
        {
            return entry.FullName.EndsWith("/", StringComparison.Ordinal) ||
                   entry.FullName.EndsWith("\\", StringComparison.Ordinal);
        }

        private static string SanitizeSegment(string segment)
        {
            if (string.IsNullOrEmpty(segment))
            {
                return "_";
            }

            string s;
            try
            {
                s = segment.Normalize(NormalizationForm.FormC);
            }
            catch
            {
                s = segment;
            }

            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c < 0x20 || Array.IndexOf(InvalidFileNameChars, c) >= 0)
                {
                    sb.Append('_');
                }
                else
                {
                    sb.Append(c);
                }
            }

            string cleaned = sb.ToString().TrimEnd(' ', '.');
            if (string.IsNullOrEmpty(cleaned) || cleaned == "." || cleaned == "..")
            {
                return "_";
            }

            string baseName = Path.GetFileNameWithoutExtension(cleaned);
            if (!string.IsNullOrEmpty(baseName) && ReservedNames.Contains(baseName))
            {
                cleaned = "_" + cleaned;
            }

            return cleaned;
        }

        private static string GetUniqueDirectoryPath(string parentDir, string baseName)
        {
            string candidate = Path.Combine(parentDir, baseName);
            if (!Directory.Exists(candidate) && !File.Exists(candidate))
            {
                return candidate;
            }

            int index = 1;
            while (true)
            {
                candidate = Path.Combine(parentDir, string.Format("{0} ({1})", baseName, index));
                if (!Directory.Exists(candidate) && !File.Exists(candidate))
                {
                    return candidate;
                }
                index++;
            }
        }
    }

    internal sealed class MainForm : Form
    {
        private readonly string[] _startupArgs;
        private Button _btnSelectFiles;
        private Button _btnSelectFolder;
        private Button _btnClear;
        private CheckBox _chkAutoOpen;
        private Panel _dropPanel;
        private Label _lblDropTitle;
        private Label _lblDropHint;
        private ProgressBar _progressBar;
        private Label _lblStatus;
        private ListView _listView;
        private Button _btnOpenSelected;
        private Label _lblFooterHint;
        private BackgroundWorker _worker;
        private bool _isDragOver;
        private bool _isBusy;

        public MainForm(string[] startupArgs)
        {
            _startupArgs = startupArgs;
            InitializeUi();
            InitializeWorker();
        }

        private void InitializeUi()
        {
            Text = "MacZip 解压工具";
            Size = new Size(740, 540);
            MinimumSize = new Size(620, 460);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(247, 249, 252);
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular);
            AllowDrop = true;

            DragEnter += OnDragEnterHandler;
            DragLeave += OnDragLeaveHandler;
            DragDrop += OnDragDropHandler;

            // Top toolbar
            Panel topPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 52,
                Padding = new Padding(16, 10, 16, 8),
                BackColor = Color.White
            };

            _btnSelectFiles = CreateButton("选择 ZIP 文件...", true);
            _btnSelectFiles.Location = new Point(16, 10);
            _btnSelectFiles.Size = new Size(136, 32);
            _btnSelectFiles.Click += OnSelectFilesClick;

            _btnSelectFolder = CreateButton("选择文件夹...", false);
            _btnSelectFolder.Location = new Point(162, 10);
            _btnSelectFolder.Size = new Size(120, 32);
            _btnSelectFolder.Click += OnSelectFolderClick;

            _chkAutoOpen = new CheckBox
            {
                Text = "单包解压后自动打开目录",
                Checked = true,
                AutoSize = true,
                Location = new Point(298, 16),
                ForeColor = Color.FromArgb(51, 65, 85)
            };

            _btnClear = CreateButton("清空列表", false);
            _btnClear.Size = new Size(92, 32);
            _btnClear.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnClear.Location = new Point(topPanel.Width - 108, 10);
            _btnClear.Click += OnClearClick;

            topPanel.Controls.Add(_btnSelectFiles);
            topPanel.Controls.Add(_btnSelectFolder);
            topPanel.Controls.Add(_chkAutoOpen);
            topPanel.Controls.Add(_btnClear);

            // Drop zone
            Panel dropContainer = new Panel
            {
                Dock = DockStyle.Top,
                Height = 132,
                Padding = new Padding(16, 14, 16, 10),
                BackColor = Color.Transparent
            };

            _dropPanel = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Color.White,
                Cursor = Cursors.Hand,
                AllowDrop = true
            };
            _dropPanel.Paint += OnDropPanelPaint;
            _dropPanel.Click += OnSelectFilesClick;
            _dropPanel.DragEnter += OnDragEnterHandler;
            _dropPanel.DragLeave += OnDragLeaveHandler;
            _dropPanel.DragDrop += OnDragDropHandler;

            _lblDropTitle = new Label
            {
                Text = "将 .zip 文件或文件夹拖放到此处（或点击选择）",
                Font = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 41, 59),
                TextAlign = ContentAlignment.BottomCenter,
                Dock = DockStyle.Top,
                Height = 52,
                Cursor = Cursors.Hand
            };
            _lblDropTitle.Click += OnSelectFilesClick;

            _lblDropHint = new Label
            {
                Text = "自动识别 UTF-8 / GBK 编码  ·  自动过滤 __MACOSX  ·  同名目录自动重命名不覆盖",
                Font = new Font("Microsoft YaHei UI", 8.8f, FontStyle.Regular),
                ForeColor = Color.FromArgb(100, 116, 139),
                TextAlign = ContentAlignment.TopCenter,
                Dock = DockStyle.Fill,
                Padding = new Padding(8, 6, 8, 0),
                Cursor = Cursors.Hand
            };
            _lblDropHint.Click += OnSelectFilesClick;

            _dropPanel.Controls.Add(_lblDropHint);
            _dropPanel.Controls.Add(_lblDropTitle);
            dropContainer.Controls.Add(_dropPanel);

            // Progress area
            Panel progressPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 46,
                Padding = new Padding(16, 0, 16, 6),
                BackColor = Color.Transparent
            };

            _lblStatus = new Label
            {
                Text = "就绪：拖入压缩包即可开始解压",
                Dock = DockStyle.Top,
                Height = 22,
                ForeColor = Color.FromArgb(71, 85, 105),
                AutoEllipsis = true
            };

            _progressBar = new ProgressBar
            {
                Dock = DockStyle.Bottom,
                Height = 14,
                Style = ProgressBarStyle.Continuous,
                Minimum = 0,
                Maximum = 100,
                Value = 0
            };

            progressPanel.Controls.Add(_lblStatus);
            progressPanel.Controls.Add(_progressBar);

            // Bottom bar
            Panel bottomPanel = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 50,
                Padding = new Padding(16, 8, 16, 10),
                BackColor = Color.White
            };

            _lblFooterHint = new Label
            {
                Text = "提示：双击列表中的结果可直接打开解压目录；原 zip 文件始终保留",
                AutoSize = true,
                Location = new Point(16, 16),
                ForeColor = Color.FromArgb(100, 116, 139)
            };

            _btnOpenSelected = CreateButton("打开选中目录", true);
            _btnOpenSelected.Size = new Size(124, 32);
            _btnOpenSelected.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnOpenSelected.Location = new Point(bottomPanel.Width - 140, 9);
            _btnOpenSelected.Enabled = false;
            _btnOpenSelected.Click += OnOpenSelectedClick;

            bottomPanel.Controls.Add(_lblFooterHint);
            bottomPanel.Controls.Add(_btnOpenSelected);

            // Result ListView
            Panel listContainer = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(16, 4, 16, 12),
                BackColor = Color.Transparent
            };

            _listView = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                MultiSelect = false,
                HideSelection = false,
                BackColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };

            _listView.Columns.Add("状态", 68);
            _listView.Columns.Add("压缩包", 210);
            _listView.Columns.Add("文件数", 64);
            _listView.Columns.Add("编码", 64);
            _listView.Columns.Add("输出目录 / 说明", 280);

            _listView.SelectedIndexChanged += OnListSelectionChanged;
            _listView.DoubleClick += OnOpenSelectedClick;

            listContainer.Controls.Add(_listView);

            // Assemble in Dock order
            Controls.Add(listContainer);
            Controls.Add(progressPanel);
            Controls.Add(dropContainer);
            Controls.Add(topPanel);
            Controls.Add(bottomPanel);

            Shown += OnFormShown;
        }

        private Button CreateButton(string text, bool primary)
        {
            Button btn = new Button
            {
                Text = text,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };

            if (primary)
            {
                btn.BackColor = Color.FromArgb(37, 99, 235);
                btn.ForeColor = Color.White;
                btn.FlatAppearance.BorderSize = 0;
            }
            else
            {
                btn.BackColor = Color.FromArgb(241, 245, 249);
                btn.ForeColor = Color.FromArgb(30, 41, 59);
                btn.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
                btn.FlatAppearance.BorderSize = 1;
            }

            return btn;
        }

        private void InitializeWorker()
        {
            _worker = new BackgroundWorker
            {
                WorkerReportsProgress = true
            };
            _worker.DoWork += OnWorkerDoWork;
            _worker.ProgressChanged += OnWorkerProgressChanged;
            _worker.RunWorkerCompleted += OnWorkerCompleted;
        }

        private void OnFormShown(object sender, EventArgs e)
        {
            if (_startupArgs != null && _startupArgs.Length > 0)
            {
                StartExtraction(_startupArgs);
            }
        }

        private void OnDropPanelPaint(object sender, PaintEventArgs e)
        {
            Rectangle rect = new Rectangle(2, 2, _dropPanel.Width - 5, _dropPanel.Height - 5);
            Color borderColor = _isDragOver
                ? Color.FromArgb(37, 99, 235)
                : Color.FromArgb(148, 163, 184);

            if (_isDragOver)
            {
                using (SolidBrush fill = new SolidBrush(Color.FromArgb(239, 246, 255)))
                {
                    e.Graphics.FillRectangle(fill, rect);
                }
            }

            using (Pen pen = new Pen(borderColor, _isDragOver ? 2f : 1.5f))
            {
                pen.DashStyle = DashStyle.Dash;
                e.Graphics.DrawRectangle(pen, rect);
            }
        }

        private void OnDragEnterHandler(object sender, DragEventArgs e)
        {
            if (_isBusy)
            {
                e.Effect = DragDropEffects.None;
                return;
            }

            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effect = DragDropEffects.Copy;
                _isDragOver = true;
                _dropPanel.Invalidate();
            }
            else
            {
                e.Effect = DragDropEffects.None;
            }
        }

        private void OnDragLeaveHandler(object sender, EventArgs e)
        {
            _isDragOver = false;
            _dropPanel.Invalidate();
        }

        private void OnDragDropHandler(object sender, DragEventArgs e)
        {
            _isDragOver = false;
            _dropPanel.Invalidate();

            if (_isBusy)
            {
                return;
            }

            string[] paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths != null && paths.Length > 0)
            {
                StartExtraction(paths);
            }
        }

        private void OnSelectFilesClick(object sender, EventArgs e)
        {
            if (_isBusy)
            {
                return;
            }

            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = "选择要解压的 ZIP 文件";
                dlg.Filter = "ZIP 压缩包 (*.zip)|*.zip|所有文件 (*.*)|*.*";
                dlg.Multiselect = true;
                if (dlg.ShowDialog(this) == DialogResult.OK && dlg.FileNames.Length > 0)
                {
                    StartExtraction(dlg.FileNames);
                }
            }
        }

        private void OnSelectFolderClick(object sender, EventArgs e)
        {
            if (_isBusy)
            {
                return;
            }

            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "选择包含 ZIP 压缩包的文件夹（会自动扫描子目录）";
                if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(dlg.SelectedPath))
                {
                    StartExtraction(new string[] { dlg.SelectedPath });
                }
            }
        }

        private void OnClearClick(object sender, EventArgs e)
        {
            if (_isBusy)
            {
                return;
            }
            _listView.Items.Clear();
            _btnOpenSelected.Enabled = false;
            _progressBar.Value = 0;
            _lblStatus.Text = "就绪：拖入压缩包即可开始解压";
        }

        private void OnListSelectionChanged(object sender, EventArgs e)
        {
            _btnOpenSelected.Enabled = GetSelectedOutputDir() != null;
        }

        private void OnOpenSelectedClick(object sender, EventArgs e)
        {
            string dir = GetSelectedOutputDir();
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                OpenFolderInExplorer(dir);
            }
        }

        private string GetSelectedOutputDir()
        {
            if (_listView.SelectedItems.Count == 0)
            {
                return null;
            }

            ExtractResult res = _listView.SelectedItems[0].Tag as ExtractResult;
            if (res != null && res.Success && !string.IsNullOrEmpty(res.OutputDir))
            {
                return res.OutputDir;
            }
            return null;
        }

        private void StartExtraction(string[] rawPaths)
        {
            List<string> zips = MacZipExtractor.CollectZipFiles(rawPaths);
            if (zips.Count == 0)
            {
                MessageBox.Show(this, "未找到 .zip 文件。请拖入或选择 .zip 压缩包（或包含 .zip 的文件夹）。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            SetBusy(true);
            _progressBar.Value = 0;
            _lblStatus.Text = string.Format("准备解压 {0} 个压缩包...", zips.Count);
            _worker.RunWorkerAsync(zips);
        }

        private void SetBusy(bool busy)
        {
            _isBusy = busy;
            _btnSelectFiles.Enabled = !busy;
            _btnSelectFolder.Enabled = !busy;
            _btnClear.Enabled = !busy;
        }

        private void OnWorkerDoWork(object sender, DoWorkEventArgs e)
        {
            List<string> zips = (List<string>)e.Argument;
            List<ExtractResult> results = new List<ExtractResult>(zips.Count);

            for (int i = 0; i < zips.Count; i++)
            {
                string zip = zips[i];
                int percentStart = (int)((i * 100.0) / zips.Count);
                _worker.ReportProgress(percentStart, string.Format("正在解压 ({0}/{1}): {2}", i + 1, zips.Count, Path.GetFileName(zip)));

                ExtractResult res = MacZipExtractor.Extract(zip, null);
                results.Add(res);

                int percentDone = (int)(((i + 1) * 100.0) / zips.Count);
                _worker.ReportProgress(percentDone, res);
            }

            e.Result = results;
        }

        private void OnWorkerProgressChanged(object sender, ProgressChangedEventArgs e)
        {
            _progressBar.Value = Math.Max(0, Math.Min(100, e.ProgressPercentage));

            string statusText = e.UserState as string;
            if (statusText != null)
            {
                _lblStatus.Text = statusText;
                return;
            }

            ExtractResult res = e.UserState as ExtractResult;
            if (res != null)
            {
                AddResultItem(res);
            }
        }

        private void OnWorkerCompleted(object sender, RunWorkerCompletedEventArgs e)
        {
            SetBusy(false);

            List<ExtractResult> results = e.Result as List<ExtractResult>;
            if (results == null)
            {
                _lblStatus.Text = "解压异常中断";
                return;
            }

            int okCount = 0;
            int failCount = 0;
            ExtractResult singleSuccess = null;

            foreach (ExtractResult res in results)
            {
                if (res.Success)
                {
                    okCount++;
                    singleSuccess = res;
                }
                else
                {
                    failCount++;
                }
            }

            _progressBar.Value = 100;
            _lblStatus.Text = string.Format("全部完成：成功 {0} 个，失败 {1} 个", okCount, failCount);

            if (results.Count == 1 && okCount == 1 && _chkAutoOpen.Checked && singleSuccess != null)
            {
                OpenFolderInExplorer(singleSuccess.OutputDir);
            }
        }

        private void AddResultItem(ExtractResult res)
        {
            ListViewItem item = new ListViewItem(res.Success ? "成功" : "失败");
            item.SubItems.Add(Path.GetFileName(res.ZipPath));
            item.SubItems.Add(res.Success ? res.FileCount.ToString() : "-");
            item.SubItems.Add(string.IsNullOrEmpty(res.EncodingName) ? "-" : res.EncodingName);
            item.SubItems.Add(res.Success ? res.OutputDir : res.ErrorMessage);
            item.Tag = res;
            item.ForeColor = res.Success ? Color.FromArgb(21, 128, 61) : Color.FromArgb(185, 28, 28);

            _listView.Items.Insert(0, item);
            item.Selected = true;
        }

        private static void OpenFolderInExplorer(string dir)
        {
            try
            {
                Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch
            {
            }
        }
    }
}
