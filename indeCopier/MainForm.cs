using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace indeCopier
{
    public class MainForm : Form
    {
        // Controls
        private Button btnStartStop;
        private Button btnScan;
        private Button btnClear;
        private Button btnCopy;
        private Button btnSave;
        private RichTextBox txtClipboard;
        private RichTextBox txtLog;
        private Label lblStatus;
        private Label lblCount;

        // State
        private bool _isCapturing;
        private bool _isScanning;
        private bool _isBusy;
        private CancellationTokenSource _cts;
        private string _lastCopied = "";
        private int _copyCount;

        // Polling timer for mouse click detection (manual mode)
        private System.Windows.Forms.Timer _pollTimer;
        private bool _wasMouseDown;

        // Scan click waiting state
        private System.Windows.Forms.Timer _scanClickTimer;
        private bool _waitingForScanClick;
        private bool _wasScanMouseDown;
        private Point _scanClickPoint;
        private Point _scanClickPoint2;
        private int _scanClickCount;
        private IntPtr _scanTreeHandle;
        private IntPtr _scanStartItem;
        private IntPtr _scanEndItem;

        // GUID detection: non-method nodes in InDe copy a GUID to clipboard
        private static readonly Regex _guidRegex = new Regex(
            @"^[{(]?[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}[})]?\s*$",
            RegexOptions.Compiled);

        // Method icon indices in InDe TreeView (82=procedure, 46=function, 56=event)
        private static readonly HashSet<int> _methodIcons = new HashSet<int> { 82, 46, 56 };

        // Library icon indices — skip entire subtree (children are library functions, not user code)
        private static readonly HashSet<int> _libraryIcons = new HashSet<int> { 82 };

        #region Native Interop

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern IntPtr CopyIcon(IntPtr hIcon);

        [DllImport("user32.dll")]
        private static extern bool SetSystemCursor(IntPtr hcur, uint id);

        [DllImport("user32.dll")]
        private static extern IntPtr LoadCursor(IntPtr hInstance, int lpCursorName);

        [DllImport("user32.dll")]
        private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, IntPtr pvParam, uint fWinIni);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr hWndParent, EnumChildProc callback, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("kernel32.dll")]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll")]
        private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, int dwSize, uint flAllocationType, uint flProtect);

        [DllImport("kernel32.dll")]
        private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, int dwSize, uint dwFreeType);

        [DllImport("kernel32.dll")]
        private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, int nSize, out int lpNumberOfBytesWritten);

        [DllImport("kernel32.dll")]
        private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, int nSize, out int lpNumberOfBytesRead);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumChildProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(int x, int y);

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("user32.dll")]
        private static extern IntPtr SetFocus(IntPtr hWnd);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        private static extern IntPtr GetParent(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

        [DllImport("user32.dll")]
        private static extern bool ClientToScreen(IntPtr hWnd, ref NPOINT lpPoint);

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int X, int Y);

        [DllImport("user32.dll")]
        private static extern void mouse_event(uint dwFlags, int dx, int dy, uint dwData, UIntPtr dwExtraInfo);

        private delegate bool EnumChildProc(IntPtr hWnd, IntPtr lParam);

        private const uint GA_ROOT = 2;
        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;

        // Native POINT for P/Invoke (not System.Drawing.Point)
        [StructLayout(LayoutKind.Sequential)]
        private struct NPOINT
        {
            public int X;
            public int Y;
        }

        // Cursor constants
        private const int VK_LBUTTON = 0x01;
        private const uint OCR_NORMAL = 32512;
        private const uint SPI_SETCURSORS = 0x0057;
        private const int IDC_CROSS = 32515;

        // TreeView messages
        private const uint TVM_GETNEXTITEM = 0x110A;
        private const uint TVM_GETITEMW = 0x113E;
        private const int TVGN_CARET = 0x0009;
        private const int TVGN_PARENT = 0x0003;
        private const uint TVIF_IMAGE = 0x0002;
        private const uint TVIF_TEXT = 0x0001;
        private const int TVGN_CHILD = 0x0004;
        private const int TVGN_NEXT = 0x0001;
        private const uint TVM_EXPAND = 0x1102;
        private const int TVE_EXPAND = 0x0002;
        private const uint TVM_SELECTITEM = 0x110B;
        private const uint TVM_GETITEMRECT = 0x1104;
        private const uint TVM_ENSUREVISIBLE = 0x1114;

        // Mouse messages (for simulated click on tree items)
        private const uint WM_LBUTTONDOWN = 0x0201;
        private const uint WM_LBUTTONUP = 0x0202;
        private const int MK_LBUTTON = 0x0001;

        // Keyboard constants (for Ctrl+C simulation)
        private const byte VK_CONTROL = 0x11;
        private const byte VK_C = 0x43;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        // Process access
        private const uint PROCESS_VM_OPERATION = 0x0008;
        private const uint PROCESS_VM_READ = 0x0010;
        private const uint PROCESS_VM_WRITE = 0x0020;
        private const uint MEM_COMMIT = 0x1000;
        private const uint MEM_RELEASE = 0x8000;
        private const uint PAGE_READWRITE = 0x04;

        // TVITEM struct layout (32-bit compatible)
        [StructLayout(LayoutKind.Sequential)]
        private struct TVITEM
        {
            public uint mask;
            public IntPtr hItem;
            public uint state;
            public uint stateMask;
            public IntPtr pszText;
            public int cchTextMax;
            public int iImage;
            public int iSelectedImage;
            public int cChildren;
            public IntPtr lParam;
        }

        #endregion

        public MainForm()
        {
            BuildUI();
            PositionFormRight();
        }

        private void BuildUI()
        {
            Text = "indeCopier (v. 1.0.0)";
            Width = 420;
            Height = 600;
            TopMost = true;
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(30, 30, 30);

            // --- Top toolbar ---
            var topPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 45,
                BackColor = Color.FromArgb(45, 45, 48),
                Padding = new Padding(5)
            };

            btnStartStop = new Button
            {
                Text = "Manual ON",
                Width = 80,
                Height = 30,
                Location = new Point(5, 5),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(0, 122, 204),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8, FontStyle.Bold)
            };
            btnStartStop.Click += BtnStartStop_Click;

            btnScan = new Button
            {
                Text = "Scan",
                Width = 90,
                Height = 30,
                Location = new Point(90, 5),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(0, 150, 80),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8, FontStyle.Bold)
            };
            btnScan.Click += BtnScan_Click;

            btnClear = new Button
            {
                Text = "Clear",
                Width = 65,
                Height = 30,
                Location = new Point(185, 5),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(60, 60, 65),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8)
            };
            btnClear.Click += (s, e) =>
            {
                txtClipboard.Clear();
                txtLog.Clear();
                _copyCount = 0;
                _lastCopied = "";
                UpdateCount();
            };

            btnCopy = new Button
            {
                Text = "\u29C9 Copy",
                Width = 65,
                Height = 30,
                Location = new Point(255, 5),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(60, 60, 65),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8)
            };
            btnCopy.Click += (s, e) =>
            {
                if (txtClipboard.TextLength > 0)
                {
                    Clipboard.SetText(txtClipboard.Text);
                    lblStatus.Text = "  Copied to clipboard!";
                    lblStatus.ForeColor = Color.LightGreen;
                }
            };

            btnSave = new Button
            {
                Text = "\uD83D\uDCBE Save...",
                Width = 70,
                Height = 30,
                Location = new Point(325, 5),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(60, 60, 65),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8)
            };
            btnSave.Click += BtnSave_Click;

            lblCount = new Label
            {
                Text = "",
                AutoSize = true,
                Location = new Point(400, 10),
                ForeColor = Color.LightGray,
                Font = new Font("Segoe UI", 9, FontStyle.Bold)
            };

            topPanel.Controls.AddRange(new Control[] {
                btnStartStop, btnScan, btnClear, btnCopy, btnSave, lblCount
            });

            // --- Status bar ---
            lblStatus = new Label
            {
                Dock = DockStyle.Bottom,
                Height = 25,
                BackColor = Color.FromArgb(45, 45, 48),
                ForeColor = Color.Gray,
                Text = "  Ready",
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 8)
            };

            // --- Log panel (header + text) ---
            var logPanel = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 160,
                BackColor = Color.FromArgb(20, 20, 20)
            };

            var logHeader = new Panel
            {
                Dock = DockStyle.Top,
                Height = 22,
                BackColor = Color.FromArgb(40, 40, 43)
            };

            var lblLogTitle = new Label
            {
                Text = "  Log",
                Dock = DockStyle.Left,
                ForeColor = Color.Gray,
                Font = new Font("Segoe UI", 7),
                TextAlign = ContentAlignment.MiddleLeft,
                AutoSize = true
            };

            var btnCopyLog = new Button
            {
                Text = "\u29C9",
                Width = 28, Height = 20,
                Dock = DockStyle.Right,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(55, 55, 58),
                ForeColor = Color.LightGray,
                Font = new Font("Segoe UI", 8),
                Cursor = Cursors.Hand
            };
            btnCopyLog.FlatAppearance.BorderSize = 0;
            btnCopyLog.Click += (s, e) =>
            {
                if (txtLog.TextLength > 0)
                {
                    Clipboard.SetText(txtLog.Text);
                    lblStatus.Text = "  Log copied to clipboard!";
                    lblStatus.ForeColor = Color.LightGreen;
                }
            };

            logHeader.Controls.Add(lblLogTitle);
            logHeader.Controls.Add(btnCopyLog);

            txtLog = new RichTextBox
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(20, 20, 20),
                ForeColor = Color.FromArgb(180, 180, 180),
                Font = new Font("Consolas", 8),
                ReadOnly = true,
                WordWrap = true,
                BorderStyle = BorderStyle.None
            };

            logPanel.Controls.Add(txtLog);
            logPanel.Controls.Add(logHeader);

            // --- Main text area ---
            txtClipboard = new RichTextBox
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(30, 30, 30),
                ForeColor = Color.FromArgb(220, 220, 220),
                Font = new Font("Consolas", 9),
                ReadOnly = true,
                WordWrap = true,
                BorderStyle = BorderStyle.None
            };

            // Order matters: Fill goes in first, then Top/Bottom dock around it
            Controls.Add(txtClipboard);
            Controls.Add(topPanel);
            Controls.Add(logPanel);
            Controls.Add(lblStatus);
        }

        private void PositionFormRight()
        {
            var screen = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(screen.Right - Width, screen.Top);
            Height = screen.Height;
        }

        private void UpdateCount()
        {
            lblCount.Text = _copyCount > 0 ? $"#{_copyCount}" : "";
        }

        #region Start / Stop (Manual Mode)

        private void BtnStartStop_Click(object sender, EventArgs e)
        {
            if (_isCapturing)
                StopCapture();
            else
                StartCapture();
        }

        private void StartCapture()
        {
            _isCapturing = true;
            _wasMouseDown = false;

            _pollTimer = new System.Windows.Forms.Timer();
            _pollTimer.Interval = 50;
            _pollTimer.Tick += PollTimer_Tick;
            _pollTimer.Start();

            var hCur = CopyIcon(LoadCursor(IntPtr.Zero, IDC_CROSS));
            SetSystemCursor(hCur, OCR_NORMAL);

            btnStartStop.Text = "Manual OFF";
            btnStartStop.BackColor = Color.FromArgb(200, 50, 50);
            btnScan.Enabled = false;
            lblStatus.Text = "  ACTIVE - click on methods in Instant Developer";
            lblStatus.ForeColor = Color.FromArgb(255, 100, 100);
        }

        private void StopCapture()
        {
            _isCapturing = false;
            _cts?.Cancel();

            if (_pollTimer != null)
            {
                _pollTimer.Stop();
                _pollTimer.Dispose();
                _pollTimer = null;
            }

            SystemParametersInfo(SPI_SETCURSORS, 0, IntPtr.Zero, 0);

            btnStartStop.Text = "Manual ON";
            btnStartStop.BackColor = Color.FromArgb(0, 122, 204);
            btnScan.Enabled = true;
            lblStatus.Text = "  Ready";
            lblStatus.ForeColor = Color.Gray;
        }

        #endregion

        #region Mouse Polling + Auto-Copy

        private void PollTimer_Tick(object sender, EventArgs e)
        {
            short raw = GetAsyncKeyState(VK_LBUTTON);
            bool isMouseDown = (raw & 0x8000) != 0;
            Point cursorPos = Cursor.Position;
            bool insideForm = Bounds.Contains(cursorPos);

            if (_wasMouseDown && !isMouseDown && !_isBusy && !insideForm)
            {
                OnExternalClick();
            }

            _wasMouseDown = isMouseDown;
        }

        private async void OnExternalClick()
        {
            if (_isBusy) return;
            _isBusy = true;

            _cts = new CancellationTokenSource();
            var token = _cts.Token;

            try
            {
                IntPtr hForeground = GetForegroundWindow();
                IntPtr hTree = FindTreeView(hForeground);
                int iconIdx = -1;
                if (hTree != IntPtr.Zero)
                {
                    iconIdx = GetSelectedItemImageIndex(hTree);
                    Log($"Icon: {iconIdx}");

                    if (!_methodIcons.Contains(iconIdx))
                    {
                        Log("  → Skipped (non-method icon)");
                        lblStatus.Text = $"  Non-method (icon {iconIdx}), skipped";
                        lblStatus.ForeColor = Color.Gray;
                        return;
                    }
                }
                else
                {
                    Log("TreeView not found - falling back to Ctrl+C");
                }

                string clipBefore = "";
                if (Clipboard.ContainsText())
                    clipBefore = Clipboard.GetText();

                lblStatus.Text = "  Ctrl+C...";
                lblStatus.ForeColor = Color.Orange;
                SendKeys.SendWait("^c");

                string clipAfter = null;
                const int pollInterval = 100;
                const int maxWait = 3000;
                int waited = 0;
                bool gotGuid = false;

                while (waited < maxWait)
                {
                    await Task.Delay(pollInterval, token);
                    waited += pollInterval;

                    if (Clipboard.ContainsText())
                    {
                        string current = Clipboard.GetText();
                        if (current != clipBefore)
                        {
                            if (_guidRegex.IsMatch(current.Trim()))
                            {
                                gotGuid = true;
                                lblStatus.Text = $"  GUID detected, polling... {waited}ms";
                                continue;
                            }
                            clipAfter = current;
                            break;
                        }
                    }

                    lblStatus.Text = $"  Polling clipboard... {waited}ms";
                }

                if (clipAfter != null && !string.IsNullOrWhiteSpace(clipAfter)
                    && clipAfter != _lastCopied)
                {
                    _lastCopied = clipAfter;
                    _copyCount++;

                    if (txtClipboard.TextLength > 0)
                        txtClipboard.AppendText(
                            "\r\n\r\n// ──────────────────────────────────\r\n\r\n");

                    txtClipboard.AppendText(clipAfter);
                    txtClipboard.ScrollToCaret();
                    UpdateCount();

                    lblStatus.Text = $"  Copied #{_copyCount} ({waited}ms) - click next method";
                    lblStatus.ForeColor = Color.LightGreen;
                    Log($"  → CODE ({waited}ms, {clipAfter.Length} chars)");
                }
                else if (gotGuid)
                {
                    lblStatus.Text = "  Non-method (GUID), skipped";
                    lblStatus.ForeColor = Color.Gray;
                    Log("  → GUID (non-method, skipped)");
                }
                else if (clipAfter != null && clipAfter == _lastCopied)
                {
                    lblStatus.Text = "  Duplicate content, skipped";
                    lblStatus.ForeColor = Color.Orange;
                }
                else
                {
                    lblStatus.Text = $"  Clipboard unchanged after {maxWait}ms (timeout)";
                    lblStatus.ForeColor = Color.Orange;
                }
            }
            catch (TaskCanceledException) { }
            finally
            {
                _isBusy = false;
            }
        }

        #endregion

        #region Tree Scan

        private void BtnScan_Click(object sender, EventArgs e)
        {
            if (_isScanning)
            {
                StopScan();
            }
            else if (_waitingForScanClick)
            {
                CancelScanWaiting();
                btnScan.Text = "Scan";
                btnScan.BackColor = Color.FromArgb(0, 150, 80);
                btnStartStop.Enabled = true;
                lblStatus.Text = "  Ready";
                lblStatus.ForeColor = Color.Gray;
            }
            else
            {
                EnterScanWaiting();
            }
        }

        private void EnterScanWaiting()
        {
            _waitingForScanClick = true;
            _wasScanMouseDown = false;
            _scanClickCount = 0;

            _scanClickTimer = new System.Windows.Forms.Timer();
            _scanClickTimer.Interval = 50;
            _scanClickTimer.Tick += ScanClickTimer_Tick;
            _scanClickTimer.Start();

            btnScan.Text = "Cancel";
            btnScan.BackColor = Color.FromArgb(200, 150, 0);
            btnStartStop.Enabled = false;

            lblStatus.Text = "  Click on the START node in InDe...";
            lblStatus.ForeColor = Color.Orange;
        }

        private void CancelScanWaiting()
        {
            _waitingForScanClick = false;
            if (_scanClickTimer != null)
            {
                _scanClickTimer.Stop();
                _scanClickTimer.Dispose();
                _scanClickTimer = null;
            }
        }

        private void ScanClickTimer_Tick(object sender, EventArgs e)
        {
            short raw = GetAsyncKeyState(VK_LBUTTON);
            bool isMouseDown = (raw & 0x8000) != 0;
            bool insideForm = Bounds.Contains(Cursor.Position);

            if (_wasScanMouseDown && !isMouseDown && !insideForm)
            {
                if (_scanClickCount == 0)
                {
                    // First click: find tree and save start item
                    _scanClickPoint = Cursor.Position;
                    IntPtr hTree = FindTreeAtClickPoint(_scanClickPoint);
                    if (hTree != IntPtr.Zero)
                    {
                        _scanTreeHandle = hTree;
                        _scanStartItem = GetSelectedItem(hTree);
                        string text = GetItemText(hTree, _scanStartItem);
                        _scanClickCount = 1;
                        Log($"Start node: \"{text}\" handle=0x{_scanStartItem.ToInt64():X}");
                        lblStatus.Text = $"  Start: \"{text}\" — now click on the END node...";
                        lblStatus.ForeColor = Color.Orange;
                    }
                    else
                    {
                        lblStatus.Text = "  TreeView not found! Try again...";
                        lblStatus.ForeColor = Color.Red;
                    }
                }
                else if (_scanClickCount == 1)
                {
                    // Second click: save end item, start scan
                    _scanClickPoint2 = Cursor.Position;
                    _scanEndItem = GetSelectedItem(_scanTreeHandle);
                    string text = GetItemText(_scanTreeHandle, _scanEndItem);
                    Log($"End node: \"{text}\" handle=0x{_scanEndItem.ToInt64():X}");
                    _scanClickCount = 0;
                    CancelScanWaiting();
                    StartScan();
                }
            }

            _wasScanMouseDown = isMouseDown;
        }

        private async void StartScan()
        {
            _isScanning = true;
            _cts = new CancellationTokenSource();

            btnScan.Text = "Stop Scan";
            btnScan.BackColor = Color.FromArgb(200, 50, 50);
            btnStartStop.Enabled = false;

            lblStatus.Text = "  Scanning...";
            lblStatus.ForeColor = Color.Cyan;

            try
            {
                await RunTreeScan(_cts.Token);
            }
            catch (TaskCanceledException)
            {
                Log("Scan cancelled by user");
            }
            catch (Exception ex)
            {
                Log($"Scan error: {ex.Message}");
            }
            finally
            {
                StopScan();
            }
        }

        private void StopScan()
        {
            _isScanning = false;
            _cts?.Cancel();
            CancelScanWaiting();

            btnScan.Text = "Scan";
            btnScan.BackColor = Color.FromArgb(0, 150, 80);
            btnStartStop.Enabled = true;

            lblStatus.Text = "  Ready";
            lblStatus.ForeColor = Color.Gray;
        }

        private async Task RunTreeScan(CancellationToken token)
        {
            // Use tree handle and items saved during the 2-click phase
            IntPtr hTree = _scanTreeHandle;
            IntPtr startItem = _scanStartItem;
            IntPtr endItem = _scanEndItem;
            bool hasEndNode = (startItem != endItem);

            if (hTree == IntPtr.Zero)
            {
                Log("ERROR: TreeView not found!");
                return;
            }
            Log($"TreeView (handle: 0x{hTree.ToInt64():X})");

            string startText = GetItemText(hTree, startItem);
            int startIcon = GetItemImageIndex(hTree, startItem);
            int startDepth = GetNodeDepthForItem(hTree, startItem);
            Log($"Start: \"{startText}\" icon={startIcon} depth={startDepth} handle=0x{startItem.ToInt64():X}");

            if (hasEndNode)
            {
                string endText = GetItemText(hTree, endItem);
                int endIcon = GetItemImageIndex(hTree, endItem);
                Log($"End: \"{endText}\" icon={endIcon} handle=0x{endItem.ToInt64():X}");
            }
            else
            {
                Log("Start == End: full subtree scan");
            }

            int nodesVisited = 0;
            int methodsCopied = 0;
            _lastCopied = "";

            // 3) DFS using a stack — pure API navigation
            //    We use item handles directly, no TVM_SELECTITEM except for Ctrl+C on methods
            var stack = new Stack<IntPtr>();

            if (hasEndNode)
            {
                // Try to find endItem as a sibling of startItem (same level)
                var siblingRange = new List<IntPtr>();
                IntPtr sib = startItem;
                while (sib != IntPtr.Zero)
                {
                    siblingRange.Add(sib);
                    if (sib == endItem) break;
                    sib = SendMessage(hTree, TVM_GETNEXTITEM, (IntPtr)TVGN_NEXT, sib);
                }

                if (siblingRange.Count > 0 && siblingRange[siblingRange.Count - 1] == endItem)
                {
                    // Start and end are siblings — push all nodes in range
                    Log($"Sibling range: {siblingRange.Count} nodes from start to end");
                    for (int i = siblingRange.Count - 1; i >= 0; i--)
                        stack.Push(siblingRange[i]);
                }
                else
                {
                    // Fallback: DFS from start only (end is a descendant)
                    stack.Push(startItem);
                }
            }
            else
            {
                stack.Push(startItem);
            }

            while (stack.Count > 0 && !token.IsCancellationRequested)
            {
                IntPtr item = stack.Pop();
                nodesVisited++;

                // Read icon and depth using the specific handle (no selection change!)
                int icon = GetItemImageIndex(hTree, item);
                int depth = GetNodeDepthForItem(hTree, item);
                string text = GetItemText(hTree, item);

                if (_methodIcons.Contains(icon))
                {
                    // Method node: simulate click to trigger InDe's full loading, then Ctrl+C
                    Log($"  Node {nodesVisited}: \"{text}\" icon={icon} (method) depth={depth}");

                    // Simulate a real mouse click on the tree item
                    // (TVM_SELECTITEM alone doesn't trigger InDe's code loading)
                    bool clicked = ClickTreeItem(hTree, item);
                    Log($"    click: {clicked}");

                    // Wait for InDe to process the click (Thread.Sleep = no message pump,
                    // so InDe stays foreground and keeps focus — same as manual mode)
                    Thread.Sleep(300);

                    string clipBefore = "";
                    if (Clipboard.ContainsText())
                        clipBefore = Clipboard.GetText();

                    // Ctrl+C exactly like manual mode does (SendKeys.SendWait)
                    SendKeys.SendWait("^c");

                    string code = await PollClipboardForCode(clipBefore, token);

                    if (code != null && code != _lastCopied)
                    {
                        _lastCopied = code;
                        _copyCount++;

                        if (txtClipboard.TextLength > 0)
                            txtClipboard.AppendText(
                                "\r\n\r\n// ──────────────────────────────────\r\n\r\n");

                        txtClipboard.AppendText(code);
                        txtClipboard.ScrollToCaret();
                        UpdateCount();
                        methodsCopied++;
                        Log($"    → CODE ({code.Length} chars)");
                    }
                    else
                    {
                        Log($"    → skip (duplicate or timeout)");
                    }
                }
                else
                {
                    Log($"  Node {nodesVisited}: \"{text}\" icon={icon} (skip) depth={depth}");
                }

                lblStatus.Text = $"  Scanning: {nodesVisited} nodes, {methodsCopied} methods copied";

                // Stop if we just processed the end node
                if (hasEndNode && item == endItem)
                {
                    Log("Reached end node, scan complete");
                    break;
                }

                // Expand this node via API (works without focus, handles closed nodes)
                SendMessage(hTree, TVM_EXPAND, (IntPtr)TVE_EXPAND, item);
                await Task.Delay(50, token);

                // Collect children via API using the item handle directly
                var children = new List<IntPtr>();
                IntPtr child = SendMessage(hTree, TVM_GETNEXTITEM, (IntPtr)TVGN_CHILD, item);
                while (child != IntPtr.Zero)
                {
                    children.Add(child);
                    child = SendMessage(hTree, TVM_GETNEXTITEM, (IntPtr)TVGN_NEXT, child);
                }

                // Library nodes: skip entire subtree (children are library functions)
                if (_libraryIcons.Contains(icon) && children.Count > 0)
                {
                    Log($"    → {children.Count} children (library, subtree skipped)");
                }
                else
                {
                    Log($"    → {children.Count} children");

                    // Push in reverse order for correct DFS (first child processed first)
                    for (int i = children.Count - 1; i >= 0; i--)
                        stack.Push(children[i]);
                }
            }

            Log($"Scan complete: {nodesVisited} nodes visited, {methodsCopied} methods copied");
            lblStatus.Text = $"  Scan complete: {methodsCopied} methods copied out of {nodesVisited} nodes";
            lblStatus.ForeColor = Color.LightGreen;

            // Show completion dialog
            ShowScanCompletedDialog(methodsCopied, nodesVisited);
        }

        private void ShowScanCompletedDialog(int methodsCopied, int nodesVisited)
        {
            using (var dlg = new Form())
            {
                dlg.Text = "Scan Complete";
                dlg.Width = 350;
                dlg.Height = 180;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.BackColor = Color.FromArgb(45, 45, 48);

                var lbl = new Label
                {
                    Text = $"Scan complete!\n{methodsCopied} methods copied out of {nodesVisited} nodes.",
                    ForeColor = Color.White,
                    Font = new Font("Segoe UI", 10),
                    Location = new Point(20, 20),
                    AutoSize = true
                };

                var btnClose = new Button
                {
                    Text = "Close",
                    Width = 90, Height = 32,
                    Location = new Point(15, 90),
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.FromArgb(60, 60, 65),
                    ForeColor = Color.White,
                    Font = new Font("Segoe UI", 9)
                };
                btnClose.Click += (s, e) => dlg.Close();

                var btnCopyClip = new Button
                {
                    Text = "\u29C9 Copy",
                    Width = 90, Height = 32,
                    Location = new Point(115, 90),
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.FromArgb(0, 122, 204),
                    ForeColor = Color.White,
                    Font = new Font("Segoe UI", 9, FontStyle.Bold)
                };
                btnCopyClip.Click += (s, e) =>
                {
                    if (txtClipboard.TextLength > 0)
                        Clipboard.SetText(txtClipboard.Text);
                    dlg.Close();
                };

                var btnExit = new Button
                {
                    Text = "Exit",
                    Width = 90, Height = 32,
                    Location = new Point(215, 90),
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.FromArgb(200, 50, 50),
                    ForeColor = Color.White,
                    Font = new Font("Segoe UI", 9)
                };
                btnExit.Click += (s, e) =>
                {
                    dlg.Close();
                    Close();
                };

                dlg.Controls.AddRange(new Control[] { lbl, btnClose, btnCopyClip, btnExit });
                dlg.ShowDialog(this);
            }
        }

        #endregion

        #region TreeView Helpers

        /// <summary>
        /// Simulates a mouse click on a specific tree item (cross-process).
        /// This triggers InDe's full click handler (loads method code etc).
        /// </summary>
        private bool ClickTreeItem(IntPtr hTreeView, IntPtr hItem)
        {
            // Ensure item is visible (scrolls tree if needed)
            SendMessage(hTreeView, TVM_ENSUREVISIBLE, IntPtr.Zero, hItem);

            // Get process handle for cross-process memory
            GetWindowThreadProcessId(hTreeView, out uint processId);
            IntPtr hProcess = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE, false, processId);
            if (hProcess == IntPtr.Zero) return false;

            try
            {
                // Allocate remote memory for RECT (16 bytes)
                const int rectSize = 16;
                IntPtr remoteMem = VirtualAllocEx(hProcess, IntPtr.Zero, rectSize, MEM_COMMIT, PAGE_READWRITE);
                if (remoteMem == IntPtr.Zero) return false;

                try
                {
                    // TVM_GETITEMRECT: input = HTREEITEM in first bytes of RECT buffer
                    byte[] itemBytes = BitConverter.GetBytes(hItem.ToInt32());
                    WriteProcessMemory(hProcess, remoteMem, itemBytes, itemBytes.Length, out _);

                    // Get item rectangle (wParam=TRUE for text bounding rect)
                    IntPtr result = SendMessage(hTreeView, TVM_GETITEMRECT, (IntPtr)1, remoteMem);
                    if (result == IntPtr.Zero)
                    {
                        // Fallback: just select it via API
                        SendMessage(hTreeView, TVM_SELECTITEM, (IntPtr)TVGN_CARET, hItem);
                        return false;
                    }

                    // Read RECT back (left, top, right, bottom)
                    byte[] rectBytes = new byte[rectSize];
                    ReadProcessMemory(hProcess, remoteMem, rectBytes, rectSize, out _);

                    int left = BitConverter.ToInt32(rectBytes, 0);
                    int top = BitConverter.ToInt32(rectBytes, 4);
                    int right = BitConverter.ToInt32(rectBytes, 8);
                    int bottom = BitConverter.ToInt32(rectBytes, 12);

                    // Convert client coords to screen coords
                    int cx = (left + right) / 2;
                    int cy = (top + bottom) / 2;
                    var screenPt = new NPOINT { X = cx, Y = cy };
                    ClientToScreen(hTreeView, ref screenPt);

                    // Move real cursor and perform real mouse click
                    SetCursorPos(screenPt.X, screenPt.Y);
                    Thread.Sleep(50);
                    mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
                    Thread.Sleep(50);
                    mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);

                    return true;
                }
                finally
                {
                    VirtualFreeEx(hProcess, remoteMem, 0, MEM_RELEASE);
                }
            }
            finally
            {
                CloseHandle(hProcess);
            }
        }

        private IntPtr FindTreeAtClickPoint(Point clickPoint)
        {
            IntPtr hTree = IntPtr.Zero;
            IntPtr hWndAtClick = WindowFromPoint(clickPoint.X, clickPoint.Y);

            if (hWndAtClick != IntPtr.Zero)
            {
                IntPtr walk = hWndAtClick;
                for (int i = 0; i < 20 && walk != IntPtr.Zero; i++)
                {
                    var sb = new StringBuilder(256);
                    GetClassName(walk, sb, 256);
                    if (sb.ToString() == "SysTreeView32")
                    {
                        hTree = walk;
                        break;
                    }
                    walk = GetParent(walk);
                }

                if (hTree == IntPtr.Zero)
                    hTree = FindTreeView(hWndAtClick);

                if (hTree == IntPtr.Zero)
                {
                    IntPtr hTop = GetAncestor(hWndAtClick, GA_ROOT);
                    if (hTop != IntPtr.Zero)
                        hTree = FindTreeView(hTop);
                }
            }

            if (hTree == IntPtr.Zero)
            {
                IntPtr dummy;
                hTree = FindInDeTreeView(out dummy);
            }

            return hTree;
        }

        private void Log(string message)
        {
            string line = $"[{DateTime.Now:HH:mm:ss}] {message}\r\n";
            txtLog.AppendText(line);
            txtLog.ScrollToCaret();
        }

        private IntPtr FindTreeView(IntPtr hWndParent)
        {
            IntPtr found = IntPtr.Zero;
            EnumChildWindows(hWndParent, (hWnd, lParam) =>
            {
                var sb = new StringBuilder(256);
                GetClassName(hWnd, sb, 256);
                if (sb.ToString() == "SysTreeView32")
                {
                    IntPtr sel = SendMessage(hWnd, TVM_GETNEXTITEM, (IntPtr)TVGN_CARET, IntPtr.Zero);
                    if (sel != IntPtr.Zero)
                    {
                        found = hWnd;
                        return false;
                    }
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        private IntPtr FindInDeTreeView(out IntPtr hTopWindow)
        {
            IntPtr foundTree = IntPtr.Zero;
            IntPtr foundTop = IntPtr.Zero;
            EnumWindows((hWnd, lParam) =>
            {
                IntPtr tree = FindTreeView(hWnd);
                if (tree != IntPtr.Zero)
                {
                    foundTree = tree;
                    foundTop = hWnd;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            hTopWindow = foundTop;
            return foundTree;
        }

        private int GetNodeDepth(IntPtr hTreeView)
        {
            IntPtr hItem = SendMessage(hTreeView, TVM_GETNEXTITEM, (IntPtr)TVGN_CARET, IntPtr.Zero);
            return GetNodeDepthForItem(hTreeView, hItem);
        }

        private int GetNodeDepthForItem(IntPtr hTreeView, IntPtr hItem)
        {
            int depth = 0;
            IntPtr current = hItem;
            while (current != IntPtr.Zero)
            {
                depth++;
                current = SendMessage(hTreeView, TVM_GETNEXTITEM, (IntPtr)TVGN_PARENT, current);
            }
            return depth;
        }

        private IntPtr GetSelectedItem(IntPtr hTreeView)
        {
            return SendMessage(hTreeView, TVM_GETNEXTITEM, (IntPtr)TVGN_CARET, IntPtr.Zero);
        }

        private async Task<string> PollClipboardForCode(string clipBefore, CancellationToken token)
        {
            const int pollInterval = 100;
            const int maxWait = 3000;
            int waited = 0;

            while (waited < maxWait)
            {
                await Task.Delay(pollInterval, token);
                waited += pollInterval;

                if (Clipboard.ContainsText())
                {
                    string current = Clipboard.GetText();
                    if (current != clipBefore)
                    {
                        if (_guidRegex.IsMatch(current.Trim()))
                            continue;
                        return current;
                    }
                }
            }
            return null;
        }

        /// <summary>
        /// Gets the image index of a specific item (cross-process).
        /// </summary>
        private int GetItemImageIndex(IntPtr hTreeView, IntPtr hItem)
        {
            if (hItem == IntPtr.Zero)
                return -1;

            GetWindowThreadProcessId(hTreeView, out uint processId);
            IntPtr hProcess = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE, false, processId);
            if (hProcess == IntPtr.Zero)
                return -1;

            try
            {
                int structSize = Marshal.SizeOf(typeof(TVITEM));
                IntPtr remoteMem = VirtualAllocEx(hProcess, IntPtr.Zero, structSize, MEM_COMMIT, PAGE_READWRITE);
                if (remoteMem == IntPtr.Zero)
                    return -1;

                try
                {
                    var item = new TVITEM
                    {
                        mask = TVIF_IMAGE,
                        hItem = hItem
                    };

                    byte[] buffer = new byte[structSize];
                    IntPtr localPtr = Marshal.AllocHGlobal(structSize);
                    try
                    {
                        Marshal.StructureToPtr(item, localPtr, false);
                        Marshal.Copy(localPtr, buffer, 0, structSize);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(localPtr);
                    }

                    WriteProcessMemory(hProcess, remoteMem, buffer, structSize, out _);
                    SendMessage(hTreeView, TVM_GETITEMW, IntPtr.Zero, remoteMem);

                    byte[] resultBuffer = new byte[structSize];
                    ReadProcessMemory(hProcess, remoteMem, resultBuffer, structSize, out _);

                    IntPtr resultPtr = Marshal.AllocHGlobal(structSize);
                    try
                    {
                        Marshal.Copy(resultBuffer, 0, resultPtr, structSize);
                        var result = (TVITEM)Marshal.PtrToStructure(resultPtr, typeof(TVITEM));
                        return result.iImage;
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(resultPtr);
                    }
                }
                finally
                {
                    VirtualFreeEx(hProcess, remoteMem, 0, MEM_RELEASE);
                }
            }
            finally
            {
                CloseHandle(hProcess);
            }
        }

        /// <summary>
        /// Gets the image index of the currently selected item (wrapper for manual mode).
        /// </summary>
        private int GetSelectedItemImageIndex(IntPtr hTreeView)
        {
            IntPtr hItem = SendMessage(hTreeView, TVM_GETNEXTITEM, (IntPtr)TVGN_CARET, IntPtr.Zero);
            return GetItemImageIndex(hTreeView, hItem);
        }

        /// <summary>
        /// Gets the text of a specific item (cross-process).
        /// </summary>
        private string GetItemText(IntPtr hTreeView, IntPtr hItem)
        {
            if (hItem == IntPtr.Zero)
                return "(null)";

            GetWindowThreadProcessId(hTreeView, out uint processId);
            IntPtr hProcess = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE, false, processId);
            if (hProcess == IntPtr.Zero)
                return "(error)";

            try
            {
                const int maxTextLen = 260;
                int textBufSize = maxTextLen * 2; // Unicode = 2 bytes per char
                int structSize = Marshal.SizeOf(typeof(TVITEM));
                int totalSize = structSize + textBufSize;

                IntPtr remoteMem = VirtualAllocEx(hProcess, IntPtr.Zero, totalSize, MEM_COMMIT, PAGE_READWRITE);
                if (remoteMem == IntPtr.Zero)
                    return "(alloc error)";

                try
                {
                    IntPtr remoteTextPtr = new IntPtr(remoteMem.ToInt64() + structSize);

                    var item = new TVITEM
                    {
                        mask = TVIF_TEXT,
                        hItem = hItem,
                        pszText = remoteTextPtr,
                        cchTextMax = maxTextLen
                    };

                    byte[] buffer = new byte[structSize];
                    IntPtr localPtr = Marshal.AllocHGlobal(structSize);
                    try
                    {
                        Marshal.StructureToPtr(item, localPtr, false);
                        Marshal.Copy(localPtr, buffer, 0, structSize);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(localPtr);
                    }

                    WriteProcessMemory(hProcess, remoteMem, buffer, structSize, out _);
                    SendMessage(hTreeView, TVM_GETITEMW, IntPtr.Zero, remoteMem);

                    byte[] textBuffer = new byte[textBufSize];
                    ReadProcessMemory(hProcess, remoteTextPtr, textBuffer, textBufSize, out _);

                    string text = Encoding.Unicode.GetString(textBuffer);
                    int nullIdx = text.IndexOf('\0');
                    if (nullIdx >= 0)
                        text = text.Substring(0, nullIdx);
                    return text;
                }
                finally
                {
                    VirtualFreeEx(hProcess, remoteMem, 0, MEM_RELEASE);
                }
            }
            finally
            {
                CloseHandle(hProcess);
            }
        }

        #endregion

        #region Save

        private void BtnSave_Click(object sender, EventArgs e)
        {
            using (var dlg = new SaveFileDialog())
            {
                dlg.Filter = "Text files|*.txt|All files|*.*";
                dlg.DefaultExt = "txt";
                dlg.FileName = "exported_code.txt";

                if (dlg.ShowDialog() == DialogResult.OK)
                {
                    File.WriteAllText(dlg.FileName, txtClipboard.Text);
                    lblStatus.Text = $"  Saved: {Path.GetFileName(dlg.FileName)}";
                    lblStatus.ForeColor = Color.LightGreen;
                }
            }
        }

        #endregion

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_isCapturing)
                StopCapture();
            if (_isScanning || _waitingForScanClick)
                StopScan();
            base.OnFormClosing(e);
        }
    }
}
