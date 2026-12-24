using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("ScrollRevive")]
[assembly: AssemblyDescription("Adaptive mouse-wheel direction filter for worn encoders")]
[assembly: AssemblyCompany("sebvannistel")]
[assembly: AssemblyProduct("ScrollRevive")]
[assembly: AssemblyCopyright("Copyright © 2026 sebvannistel")]
[assembly: AssemblyVersion("0.2.0.0")]
[assembly: AssemblyFileVersion("0.2.0.0")]

internal static class ScrollRevive
{
    private const int WhMouseLl = 14;
    private const int WmMouseWheel = 0x020A;
    private const int DefaultLockMilliseconds = 250;
    private const int MinimumAdaptiveMilliseconds = 60;
    private const int MaximumAdaptiveMilliseconds = 300;
    private const int MinimumSustainedReversalGapMilliseconds = 10;
    private const int SustainedReversalGapMilliseconds = 150;
    private const int HistoryCapacity = 100;
    private const int BounceSampleCapacity = 32;

    private static readonly LowLevelMouseProc HookCallback = MouseHookCallback;
    private static readonly object StateLock = new object();
    private static readonly Stopwatch RunningTime = Stopwatch.StartNew();
    private static readonly WheelEvent[] History = new WheelEvent[HistoryCapacity];
    private static readonly int[] BounceSamples = new int[BounceSampleCapacity];

    private static IntPtr hookHandle = IntPtr.Zero;
    private static NotifyIcon trayIcon;
    private static DiagnosticsForm diagnosticsForm;
    private static System.Windows.Forms.Timer statusTimer;
    private static bool enabled = true;
    private static bool adaptiveMode = true;
    private static int manualLockMilliseconds = DefaultLockMilliseconds;
    private static int adaptiveLockMilliseconds = DefaultLockMilliseconds;
    private static int lastAcceptedDirection;
    private static long lastAcceptedAt;
    private static long lastRawAt;
    private static WheelEvent pendingOppositeEvent;
    private static int pendingOppositeDirection;
    private static long pendingOppositeAt;
    private static int historyNext;
    private static int historyCount;
    private static int bounceSampleNext;
    private static int bounceSampleCount;
    private static long eventSequence;
    private static long totalEvents;
    private static long totalBlocked;
    private static long totalConfirmedBounces;
    private static long totalSustainedReversals;

    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length > 0 && String.Equals(args[0], "--startup", StringComparison.OrdinalIgnoreCase))
            Thread.Sleep(5000);

        bool ownsMutex;
        using (var mutex = new Mutex(true, "ScrollRevive-7F9D30A9", out ownsMutex))
        {
            if (!ownsMutex)
                return;

            manualLockMilliseconds = ReadManualLockMilliseconds();
            adaptiveMode = ReadAdaptiveMode();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            hookHandle = SetHook(HookCallback);
            if (hookHandle == IntPtr.Zero)
            {
                MessageBox.Show("ScrollRevive could not start its mouse hook.", "ScrollRevive",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            CreateTrayIcon();
            Application.ApplicationExit += delegate { CleanUp(); };
            Application.Run();
        }
    }

    private static void CreateTrayIcon()
    {
        var menu = new ContextMenuStrip();
        var enabledItem = new ToolStripMenuItem("Filtering enabled") { Checked = true, CheckOnClick = true };
        enabledItem.CheckedChanged += delegate
        {
            enabled = enabledItem.Checked;
            ResetDirectionState();
            UpdateTooltip();
        };
        menu.Items.Add(enabledItem);

        var adaptiveItem = new ToolStripMenuItem("Adaptive timing (recommended)")
        {
            Checked = adaptiveMode,
            CheckOnClick = true
        };
        menu.Items.Add(adaptiveItem);

        var timingMenu = new ToolStripMenuItem("Manual lock time");
        foreach (int milliseconds in new[] { 100, 175, 250, 325, 400 })
        {
            int selectedValue = milliseconds;
            var item = new ToolStripMenuItem(milliseconds + " ms")
            {
                Checked = milliseconds == manualLockMilliseconds
            };
            item.Click += delegate
            {
                manualLockMilliseconds = selectedValue;
                adaptiveMode = false;
                adaptiveItem.Checked = false;
                foreach (ToolStripMenuItem sibling in timingMenu.DropDownItems)
                    sibling.Checked = ReferenceEquals(sibling, item);
                WriteManualLockMilliseconds(selectedValue);
                WriteAdaptiveMode(false);
                ResetDirectionState();
                UpdateTooltip();
            };
            timingMenu.DropDownItems.Add(item);
        }
        menu.Items.Add(timingMenu);

        adaptiveItem.CheckedChanged += delegate
        {
            adaptiveMode = adaptiveItem.Checked;
            WriteAdaptiveMode(adaptiveMode);
            ResetDirectionState();
            UpdateTooltip();
        };

        menu.Items.Add(new ToolStripSeparator());
        var diagnosticsItem = new ToolStripMenuItem("Show diagnostics (last 100 events)");
        diagnosticsItem.Click += delegate { ShowDiagnostics(); };
        menu.Items.Add(diagnosticsItem);

        var resetItem = new ToolStripMenuItem("Reset diagnostics");
        resetItem.Click += delegate { ResetDiagnostics(); };
        menu.Items.Add(resetItem);
        menu.Items.Add(new ToolStripSeparator());

        var exitItem = new ToolStripMenuItem("Exit");
        exitItem.Click += delegate { Application.Exit(); };
        menu.Items.Add(exitItem);

        trayIcon = new NotifyIcon
        {
            Icon = LoadApplicationIcon(),
            ContextMenuStrip = menu,
            Visible = true
        };
        trayIcon.DoubleClick += delegate { ShowDiagnostics(); };

        statusTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        statusTimer.Tick += delegate { UpdateTooltip(); };
        statusTimer.Start();
        UpdateTooltip();
    }

    private static Icon LoadApplicationIcon()
    {
        try
        {
            Icon icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            if (icon != null)
                return icon;
        }
        catch { }
        return SystemIcons.Application;
    }

    private static IntPtr MouseHookCallback(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && message.ToInt32() == WmMouseWheel && enabled)
        {
            var mouseData = (MsllHookStruct)Marshal.PtrToStructure(data, typeof(MsllHookStruct));
            int delta = unchecked((short)((mouseData.mouseData >> 16) & 0xffff));
            if (ProcessWheelEvent(delta, RunningTime.ElapsedMilliseconds))
                return new IntPtr(1);
        }

        return CallNextHookEx(hookHandle, code, message, data);
    }

    private static bool ProcessWheelEvent(int delta, long now)
    {
        int direction = Math.Sign(delta);
        bool block = false;

        lock (StateLock)
        {
            int activeLock = adaptiveMode ? adaptiveLockMilliseconds : manualLockMilliseconds;
            ResolveExpiredCandidate(now, activeLock);

            var wheelEvent = new WheelEvent
            {
                Sequence = ++eventSequence,
                TimeMilliseconds = now,
                Direction = direction,
                Delta = delta,
                SincePreviousRawMilliseconds = lastRawAt == 0 ? 0 : now - lastRawAt,
                LockMilliseconds = activeLock
            };
            lastRawAt = now;
            totalEvents++;

            if (lastAcceptedDirection == 0)
            {
                wheelEvent.Outcome = "accepted: initial";
                AcceptDirection(direction, now);
            }
            else if (direction == lastAcceptedDirection)
            {
                if (pendingOppositeEvent != null)
                {
                    long returnGap = now - pendingOppositeAt;
                    if (returnGap <= Math.Max(MaximumAdaptiveMilliseconds, activeLock))
                    {
                        pendingOppositeEvent.Outcome = "BLOCKED: confirmed bounce";
                        pendingOppositeEvent.ConfirmedBounce = true;
                        totalConfirmedBounces++;
                        AddBounceSample(pendingOppositeEvent.OppositionGapMilliseconds);
                    }
                    else
                    {
                        pendingOppositeEvent.Outcome = "BLOCKED: unconfirmed reversal";
                    }
                    ClearPendingCandidate();
                }

                wheelEvent.Outcome = "accepted: continuing";
                AcceptDirection(direction, now);
            }
            else
            {
                long sinceAccepted = now - lastAcceptedAt;
                wheelEvent.OppositionGapMilliseconds = (int)Math.Min(Int32.MaxValue, Math.Max(0, sinceAccepted));

                if (sinceAccepted >= activeLock)
                {
                    if (pendingOppositeEvent != null)
                        pendingOppositeEvent.Outcome = "BLOCKED: unconfirmed reversal";
                    ClearPendingCandidate();
                    wheelEvent.Outcome = "accepted: reversal after pause";
                    AcceptDirection(direction, now);
                }
                else if (pendingOppositeEvent != null &&
                         pendingOppositeDirection == direction &&
                         now - pendingOppositeAt < MinimumSustainedReversalGapMilliseconds)
                {
                    wheelEvent.Outcome = "BLOCKED: rapid bounce chatter";
                    totalBlocked++;
                    block = true;
                }
                else if (pendingOppositeEvent != null &&
                         pendingOppositeDirection == direction &&
                         now - pendingOppositeAt <= SustainedReversalGapMilliseconds)
                {
                    pendingOppositeEvent.Outcome = "BLOCKED: reversal lead-in";
                    ClearPendingCandidate();
                    wheelEvent.Outcome = "accepted: sustained reversal";
                    totalSustainedReversals++;
                    AcceptDirection(direction, now);
                }
                else
                {
                    if (pendingOppositeEvent != null)
                        pendingOppositeEvent.Outcome = "BLOCKED: unconfirmed reversal";
                    wheelEvent.Outcome = "BLOCKED: possible bounce";
                    pendingOppositeEvent = wheelEvent;
                    pendingOppositeDirection = direction;
                    pendingOppositeAt = now;
                    totalBlocked++;
                    block = true;
                }
            }

            AddHistory(wheelEvent);
        }

        return block;
    }

#if SCROLLREVIVE_TESTS
    internal static void ResetForTests(bool adaptive, int manualMilliseconds)
    {
        lock (StateLock)
        {
            enabled = true;
            adaptiveMode = adaptive;
            manualLockMilliseconds = manualMilliseconds;
            lastAcceptedDirection = 0;
            lastAcceptedAt = 0;
            eventSequence = 0;
            ResetDiagnostics();
        }
    }

    internal static FilterTestResult ProcessForTests(int delta, long now)
    {
        bool blocked = ProcessWheelEvent(delta, now);
        lock (StateLock)
        {
            int latest = (historyNext - 1 + HistoryCapacity) % HistoryCapacity;
            WheelEvent item = History[latest];
            return new FilterTestResult
            {
                Blocked = blocked,
                Outcome = item.Outcome,
                ActiveLockMilliseconds = adaptiveMode ? adaptiveLockMilliseconds : manualLockMilliseconds,
                ConfirmedBounces = totalConfirmedBounces,
                SustainedReversals = totalSustainedReversals,
                HistoryCount = historyCount
            };
        }
    }

    internal sealed class FilterTestResult
    {
        public bool Blocked;
        public string Outcome;
        public int ActiveLockMilliseconds;
        public long ConfirmedBounces;
        public long SustainedReversals;
        public int HistoryCount;
    }
#endif

    private static void AcceptDirection(int direction, long now)
    {
        lastAcceptedDirection = direction;
        lastAcceptedAt = now;
    }

    private static void ResolveExpiredCandidate(long now, int activeLock)
    {
        if (pendingOppositeEvent != null &&
            now - pendingOppositeAt > Math.Max(MaximumAdaptiveMilliseconds, activeLock))
        {
            pendingOppositeEvent.Outcome = "BLOCKED: unconfirmed reversal";
            ClearPendingCandidate();
        }
    }

    private static void ClearPendingCandidate()
    {
        pendingOppositeEvent = null;
        pendingOppositeDirection = 0;
        pendingOppositeAt = 0;
    }

    private static void AddHistory(WheelEvent wheelEvent)
    {
        History[historyNext] = wheelEvent;
        historyNext = (historyNext + 1) % HistoryCapacity;
        if (historyCount < HistoryCapacity)
            historyCount++;
    }

    private static void AddBounceSample(int milliseconds)
    {
        if (milliseconds < 0 || milliseconds > MaximumAdaptiveMilliseconds)
            return;

        BounceSamples[bounceSampleNext] = milliseconds;
        bounceSampleNext = (bounceSampleNext + 1) % BounceSampleCapacity;
        if (bounceSampleCount < BounceSampleCapacity)
            bounceSampleCount++;

        if (bounceSampleCount >= 5)
        {
            var sorted = new int[bounceSampleCount];
            Array.Copy(BounceSamples, sorted, bounceSampleCount);
            Array.Sort(sorted);
            int percentileIndex = (int)Math.Ceiling(sorted.Length * 0.90) - 1;
            int target = sorted[Math.Max(0, percentileIndex)] + 25;
            adaptiveLockMilliseconds = Math.Max(MinimumAdaptiveMilliseconds,
                Math.Min(MaximumAdaptiveMilliseconds, target));
        }
    }

    private static void ResetDirectionState()
    {
        lock (StateLock)
        {
            lastAcceptedDirection = 0;
            lastAcceptedAt = 0;
            ClearPendingCandidate();
        }
    }

    private static void ResetDiagnostics()
    {
        lock (StateLock)
        {
            Array.Clear(History, 0, History.Length);
            Array.Clear(BounceSamples, 0, BounceSamples.Length);
            historyNext = 0;
            historyCount = 0;
            bounceSampleNext = 0;
            bounceSampleCount = 0;
            totalEvents = 0;
            totalBlocked = 0;
            totalConfirmedBounces = 0;
            totalSustainedReversals = 0;
            adaptiveLockMilliseconds = DefaultLockMilliseconds;
            lastRawAt = 0;
            ClearPendingCandidate();
        }
    }

    private static string SettingsPath(string fileName)
    {
        return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, fileName);
    }

    private static int ReadManualLockMilliseconds()
    {
        try
        {
            int value;
            if (Int32.TryParse(File.ReadAllText(SettingsPath("lock-ms.txt")).Trim(), out value) &&
                value >= 50 && value <= 2000)
                return value;
        }
        catch { }
        return DefaultLockMilliseconds;
    }

    private static bool ReadAdaptiveMode()
    {
        try
        {
            string value = File.ReadAllText(SettingsPath("mode.txt")).Trim();
            return !String.Equals(value, "manual", StringComparison.OrdinalIgnoreCase);
        }
        catch { return true; }
    }

    private static void WriteManualLockMilliseconds(int value)
    {
        try { File.WriteAllText(SettingsPath("lock-ms.txt"), value.ToString()); }
        catch { }
    }

    private static void WriteAdaptiveMode(bool adaptive)
    {
        try { File.WriteAllText(SettingsPath("mode.txt"), adaptive ? "adaptive" : "manual"); }
        catch { }
    }

    private static void UpdateTooltip()
    {
        if (trayIcon == null)
            return;

        int activeLock;
        lock (StateLock)
            activeLock = adaptiveMode ? adaptiveLockMilliseconds : manualLockMilliseconds;

        trayIcon.Text = enabled
            ? "ScrollRevive: " + (adaptiveMode ? "adaptive " : "manual ") + activeLock + " ms"
            : "ScrollRevive: paused";
    }

    private static void ShowDiagnostics()
    {
        if (diagnosticsForm == null || diagnosticsForm.IsDisposed)
            diagnosticsForm = new DiagnosticsForm(BuildDiagnosticsReport, ResetDiagnostics);
        diagnosticsForm.Show();
        diagnosticsForm.WindowState = FormWindowState.Normal;
        diagnosticsForm.Activate();
    }

    private static string BuildDiagnosticsReport()
    {
        lock (StateLock)
        {
            long now = RunningTime.ElapsedMilliseconds;
            int activeLock = adaptiveMode ? adaptiveLockMilliseconds : manualLockMilliseconds;
            ResolveExpiredCandidate(now, activeLock);
            int eventsInLastSecond = 0;
            int recentConfirmed = 0;
            int recentBlocked = 0;
            int medianBounce = 0;
            int worstBounce = 0;

            if (bounceSampleCount > 0)
            {
                var sortedSamples = new int[bounceSampleCount];
                Array.Copy(BounceSamples, sortedSamples, bounceSampleCount);
                Array.Sort(sortedSamples);
                medianBounce = sortedSamples[sortedSamples.Length / 2];
                worstBounce = sortedSamples[sortedSamples.Length - 1];
            }

            for (int offset = 0; offset < historyCount; offset++)
            {
                int index = (historyNext - 1 - offset + HistoryCapacity) % HistoryCapacity;
                WheelEvent item = History[index];
                if (item == null)
                    continue;
                if (now - item.TimeMilliseconds <= 1000)
                    eventsInLastSecond++;
                if (item.ConfirmedBounce)
                    recentConfirmed++;
                if (item.Outcome.StartsWith("BLOCKED", StringComparison.Ordinal))
                    recentBlocked++;
            }

            double recentJankPercent = historyCount == 0 ? 0 : recentConfirmed * 100.0 / historyCount;
            var report = new StringBuilder(12000);
            report.AppendLine("SCROLLREVIVE - LIVE DIAGNOSTICS");
            report.AppendLine("=====================================");
            report.AppendLine("Mode:                 " + (adaptiveMode ? "Adaptive" : "Manual"));
            report.AppendLine("Current lock time:    " + activeLock + " ms");
            report.AppendLine("Adaptive range:       " + MinimumAdaptiveMilliseconds + "-" + MaximumAdaptiveMilliseconds + " ms");
            report.AppendLine("Bounce samples:       " + bounceSampleCount + " (5 needed before adaptation)");
            report.AppendLine("Median bounce timing: " + (bounceSampleCount == 0 ? "n/a" : medianBounce + " ms"));
            report.AppendLine("Worst bounce timing:  " + (bounceSampleCount == 0 ? "n/a" : worstBounce + " ms"));
            report.AppendLine("Current raw rate:     " + eventsInLastSecond + " events/second");
            report.AppendLine("Events since reset:   " + totalEvents);
            report.AppendLine("Blocked since reset:  " + totalBlocked);
            report.AppendLine("Confirmed bounces:    " + totalConfirmedBounces);
            report.AppendLine("Sustained reversals:  " + totalSustainedReversals);
            report.AppendLine("Recent jank estimate: " + recentJankPercent.ToString("0.0") + "% (confirmed bounces / last " + historyCount + ")");
            report.AppendLine("Recent blocked:       " + recentBlocked + " / " + historyCount);
            report.AppendLine();
            report.AppendLine("The newest event is shown first. History exists only in memory.");
            report.AppendLine("SEQ     AGE      DIR   DELTA  GAP    LOCK   RESULT");
            report.AppendLine("---------------------------------------------------------------");

            for (int offset = 0; offset < historyCount; offset++)
            {
                int index = (historyNext - 1 - offset + HistoryCapacity) % HistoryCapacity;
                WheelEvent item = History[index];
                if (item == null)
                    continue;
                report.Append(item.Sequence.ToString().PadLeft(6));
                report.Append("  ");
                report.Append(FormatAge(now - item.TimeMilliseconds).PadLeft(7));
                report.Append("  ");
                report.Append((item.Direction > 0 ? "UP" : "DOWN").PadRight(4));
                report.Append("  ");
                report.Append(item.Delta.ToString().PadLeft(5));
                report.Append("  ");
                report.Append((item.SincePreviousRawMilliseconds + "ms").PadLeft(6));
                report.Append("  ");
                report.Append((item.LockMilliseconds + "ms").PadLeft(6));
                report.Append("  ");
                report.AppendLine(item.Outcome);
            }

            return report.ToString();
        }
    }

    private static string FormatAge(long milliseconds)
    {
        if (milliseconds < 1000)
            return milliseconds + "ms";
        if (milliseconds < 60000)
            return (milliseconds / 1000.0).ToString("0.0") + "s";
        return (milliseconds / 60000.0).ToString("0.0") + "m";
    }

    private static IntPtr SetHook(LowLevelMouseProc callback)
    {
        using (Process process = Process.GetCurrentProcess())
        using (ProcessModule module = process.MainModule)
            return SetWindowsHookEx(WhMouseLl, callback, GetModuleHandle(module.ModuleName), 0);
    }

    private static void CleanUp()
    {
        if (statusTimer != null)
        {
            statusTimer.Stop();
            statusTimer.Dispose();
            statusTimer = null;
        }
        if (diagnosticsForm != null && !diagnosticsForm.IsDisposed)
            diagnosticsForm.Dispose();
        if (trayIcon != null)
        {
            trayIcon.Visible = false;
            trayIcon.Dispose();
            trayIcon = null;
        }
        if (hookHandle != IntPtr.Zero)
        {
            UnhookWindowsHookEx(hookHandle);
            hookHandle = IntPtr.Zero;
        }
    }

    private sealed class WheelEvent
    {
        public long Sequence;
        public long TimeMilliseconds;
        public int Direction;
        public int Delta;
        public long SincePreviousRawMilliseconds;
        public int OppositionGapMilliseconds;
        public int LockMilliseconds;
        public string Outcome;
        public bool ConfirmedBounce;
    }

    private sealed class DiagnosticsForm : Form
    {
        private readonly Func<string> reportProvider;
        private readonly Action resetAction;
        private readonly TextBox reportBox;
        private readonly System.Windows.Forms.Timer refreshTimer;

        public DiagnosticsForm(Func<string> reportProvider, Action resetAction)
        {
            this.reportProvider = reportProvider;
            this.resetAction = resetAction;
            Text = "ScrollRevive Diagnostics";
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(900, 620);
            MinimumSize = new Size(650, 400);

            reportBox = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                WordWrap = false,
                ScrollBars = ScrollBars.Both,
                Font = new Font("Consolas", 9.0f),
                BackColor = SystemColors.Window
            };

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 42,
                FlowDirection = FlowDirection.LeftToRight,
                Padding = new Padding(6)
            };
            var copyButton = new Button { Text = "Copy report", AutoSize = true };
            copyButton.Click += delegate { Clipboard.SetText(reportBox.Text); };
            var resetButton = new Button { Text = "Reset statistics", AutoSize = true };
            resetButton.Click += delegate { resetAction(); RefreshReport(); };
            var closeButton = new Button { Text = "Close", AutoSize = true };
            closeButton.Click += delegate { Hide(); };
            buttons.Controls.Add(copyButton);
            buttons.Controls.Add(resetButton);
            buttons.Controls.Add(closeButton);

            Controls.Add(reportBox);
            Controls.Add(buttons);
            FormClosing += delegate(object sender, FormClosingEventArgs args)
            {
                if (args.CloseReason == CloseReason.UserClosing)
                {
                    args.Cancel = true;
                    Hide();
                }
            };

            refreshTimer = new System.Windows.Forms.Timer { Interval = 500 };
            refreshTimer.Tick += delegate { RefreshReport(); };
            refreshTimer.Start();
            RefreshReport();
        }

        private void RefreshReport()
        {
            int selectionStart = reportBox.SelectionStart;
            reportBox.Text = reportProvider();
            reportBox.SelectionStart = Math.Min(selectionStart, reportBox.TextLength);
            reportBox.SelectionLength = 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && refreshTimer != null)
                refreshTimer.Dispose();
            base.Dispose(disposing);
        }
    }

    private delegate IntPtr LowLevelMouseProc(int code, IntPtr message, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int x; public int y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MsllHookStruct
    {
        public Point point;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr extraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int hookId, LowLevelMouseProc callback, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string moduleName);
}
