using HomeCamMonitor;
using System.Runtime.InteropServices;

namespace V2Isolation;
internal static partial class Check
{
    [DllImport("user32.dll", EntryPoint = "GetWindowRect")]
    private static extern bool GetVideoTestRect(IntPtr window, out TestVideoRect rectangle);
    [StructLayout(LayoutKind.Sequential)]
    private struct TestVideoRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", EntryPoint = "ShowWindow")]
    private static extern bool ShowVideoTestWindow(IntPtr window, int command);

    [DllImport("user32.dll", EntryPoint = "GetWindow")]
    private static extern IntPtr NextWindowBehind(IntPtr window, uint command);

    private static void TestMotionForeground()
    {
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var area = Screen.PrimaryScreen!.WorkingArea;
        var settings = new Settings
        {
            AlwaysOnTop = false, MotionDetectionEnabled = true, MinimizeWhenInactive = true,
            Cameras = [new CameraEntry { Name = "Motion", StreamUrl = "rtsp://127.0.0.1/test", Active = true, MotionEnabled = true }]
        };
        using var monitor = new MonitorForm(settings) { Bounds = new Rectangle(area.Left, area.Top, 320, 180) };
        using var editor = new Form { StartPosition = FormStartPosition.Manual,
            Bounds = new Rectangle(area.Right - 260, area.Top, 260, 180) };
        ShowVideoTestWindow(monitor.Handle, 4);
        editor.Show();
        editor.Activate();
        Application.DoEvents();
        if (NativeMethods.GetForegroundWindow() != editor.Handle)
            throw new Exception("Editor could not acquire focus.");
        var motion = typeof(MonitorForm).GetMethod("HandleMotion", hidden)!;
        var mouse = typeof(MonitorForm).GetMethod("OnMotionMouse", hidden)!;
        var hook = typeof(MonitorForm).GetField("motionMouseHook", hidden)!;
        var point = Marshal.AllocHGlobal(Marshal.SizeOf<Point>());
        try
        {
            Marshal.StructureToPtr(editor.PointToScreen(new Point(20, 20)), point, false);
            motion.Invoke(monitor, ["Motion", false]);
            mouse.Invoke(monitor, [0, (IntPtr)0x0201, point]);
            Application.DoEvents();
            if (!monitor.TopMost || (IntPtr)hook.GetValue(monitor)! != IntPtr.Zero)
                throw new Exception("Click-to-dismiss must be disabled by default.");

            var timer = (System.Windows.Forms.Timer)typeof(MonitorForm).GetField("motionRestoreTimer", hidden)!.GetValue(monitor)!;
            settings.MotionForegroundSeconds = 20;
            settings.ManualRestoreKeepForeground = true;
            settings.MinimizeAfterManualRestore = true;
            settings.ManualRestoreSeconds = 10;
            var manual = (System.Windows.Forms.Timer)typeof(MonitorForm).GetField("manualRestoreTimer", hidden)!.GetValue(monitor)!;
            var controls = (System.Windows.Forms.Timer)typeof(MonitorForm).GetField("controlsTimer", hidden)!.GetValue(monitor)!;
            controls.Start();
            monitor.ToggleFullscreen();
            settings.MotionPictureInPictureEnabled = false;
            motion.Invoke(monitor, ["Motion", false]);
            typeof(MonitorForm).GetField("sentToBackground", hidden)!.SetValue(monitor, true);
            typeof(MonitorForm).GetMethod("RestoreAfterMotion", hidden)!.Invoke(monitor, null);
            if (!timer.Enabled || monitor.WindowState == FormWindowState.Minimized)
                throw new Exception("Motion timeout minimized fullscreen.");
            monitor.ToggleFullscreen();
            monitor.MinimizeWindow();
            var editorBounds = editor.Bounds;
            editor.Bounds = new Rectangle(area.Left, area.Top, 450, 300);
            editor.Activate();
            Pump(300);
            motion.Invoke(monitor, ["Motion", false]);
            Pump(600);
            void AssertAboveEditor()
            {
                if (monitor.WindowState == FormWindowState.Minimized || !timer.Enabled || timer.Interval != 20000 ||
                    manual.Enabled || NativeMethods.GetForegroundWindow() != editor.Handle ||
                    (NativeMethods.GetWindowStyle(monitor.Handle, -20) & 8) == 0)
                    throw new Exception($"Motion restore failed: {monitor.WindowState}, manual={manual.Enabled}, style={NativeMethods.GetWindowStyle(monitor.Handle, -20):X}, focus={NativeMethods.GetForegroundWindow() == editor.Handle}");
                AssertAbove(monitor, editor);
            }

            AssertAboveEditor();
            // Reproduce a native Z-order change without changing the managed TopMost flag.
            NativeMethods.SetWindowPos(monitor.Handle, new IntPtr(-2), 0, 0, 0, 0,
                NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);
            editor.BringToFront();
            Pump(650);
            AssertAboveEditor();
            Pump(10000);
            AssertAboveEditor();
            Console.WriteLine("PASS: motion restored above editor, recovered native topmost, retained focus past manual timeout.");
            editor.Bounds = editorBounds;
            foreach (bool dismiss in new[] { false, true })
            {
                settings.DismissMotionForegroundOnOutsideClick = dismiss;
                monitor.MinimizeWindow();
                ShowVideoTestWindow(monitor.Handle, 9);
                Pump(250);
                editor.Activate();
                if (!monitor.TopMost || !manual.Enabled || manual.Interval != 10000 || timer.Enabled)
                    throw new Exception("Manual foreground missing before outside click.");
                mouse.Invoke(monitor, [0, (IntPtr)0x0201, point]);
                Pump(400);
                if (monitor.TopMost == dismiss || ((NativeMethods.GetWindowStyle(monitor.Handle, -20) & 8) != 0) == dismiss ||
                    !manual.Enabled || monitor.WindowState == FormWindowState.Minimized)
                    throw new Exception($"Incorrect manual outside click behavior (dismiss={dismiss}).");
                monitor.CheckManualRestoreTimeout(false);
                if (monitor.WindowState != FormWindowState.Minimized)
                    throw new Exception("Manual deadline lost after click.");
            }
            Console.WriteLine("PASS: manual outside click on/off and 10-second timer.");
            settings.MotionForegroundSeconds = 10;
            settings.DismissMotionForegroundOnOutsideClick = true;
            for (var repeat = 0; repeat < 2; repeat++)
            {
                motion.Invoke(monitor, ["Motion", false]);
                if (repeat == 1) Pump(4000);
                if (!monitor.TopMost || (IntPtr)hook.GetValue(monitor)! == IntPtr.Zero ||
                    NativeMethods.GetForegroundWindow() != editor.Handle)
                    throw new Exception("Motion failed to raise the monitor without activating it.");
                mouse.Invoke(monitor, [0, (IntPtr)0x0201, point]);
                Application.DoEvents();
                if (monitor.TopMost || monitor.WindowState == FormWindowState.Minimized ||
                    (IntPtr)hook.GetValue(monitor)! != IntPtr.Zero || NativeMethods.GetForegroundWindow() != editor.Handle)
                    throw new Exception("Clicking the focused editor failed to send the monitor behind it.");
                if (!timer.Enabled) throw new Exception("Outside click cancelled pending minimization.");
            }

            Pump(6500);
            if (monitor.WindowState != FormWindowState.Minimized || timer.Enabled)
                throw new Exception("Window did not minimize at the original deadline.");
            settings.MinimizeWhenInactive = false;
            motion.Invoke(monitor, ["Motion", false]);
            Application.DoEvents();
            mouse.Invoke(monitor, [0, (IntPtr)0x0201, point]);
            Application.DoEvents();
            if (timer.Enabled || monitor.TopMost || monitor.WindowState == FormWindowState.Minimized)
                throw new Exception("Background-only mode should stay visible without a timer.");

            settings.AlwaysOnTop = true;
            monitor.TopMost = true;
            motion.Invoke(monitor, ["Motion", false]);
            mouse.Invoke(monitor, [0, (IntPtr)0x0201, point]);
            Application.DoEvents();
            if (!monitor.TopMost || (IntPtr)hook.GetValue(monitor)! != IntPtr.Zero)
                throw new Exception("Always-on-top should keep the monitor above the editor.");

            settings.AlwaysOnTop = false;
            settings.BringToForegroundOnMotion = false;
            monitor.TopMost = false;
            motion.Invoke(monitor, ["Motion", false]);
            if (monitor.TopMost || (IntPtr)hook.GetValue(monitor)! != IntPtr.Zero)
                throw new Exception("Motion brought the monitor forward with the option disabled.");
            using var dialog = new SettingsForm(settings, SettingsLocation.DefaultFolder);
            var foregroundOption = (CheckBox)dialog.Controls.Find("BringToForegroundOnMotion", true).Single();
            if (!foregroundOption.Enabled || foregroundOption.Checked)
                throw new Exception("The settings dialog did not show the saved foreground option.");
        }
        finally { Marshal.FreeHGlobal(point); }
        using var about = new AboutDialog();
        var version = about.Controls.Find("AboutVersion", true).Single().Text;
        Console.WriteLine(version);
        Console.WriteLine("PASS: focus retained, click dismisses motion, new motion raises window, both foreground settings work.");
    }

    private static void TestRestoreLayout()
    {
        var initial = SettingsStore.CreateForNewInstallation();
        initial.MotionRetentionDays = 0; initial.Width = 640; initial.Height = 360;
        using var monitor = new MonitorForm(initial);
        var video = (Panel)typeof(MonitorForm).GetField("video", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(monitor)!;
        // Native visibility exercises WM_SIZE without running camera setup or
        // touching saved settings through the normal Shown/Closing lifecycle.
        ShowVideoTestWindow(monitor.Handle, 4);
        Application.DoEvents();
        var original = video.Size;
        Console.WriteLine($"Before: form={monitor.Size}, client={monitor.ClientSize}, video={video.Size}");
        ShowVideoTestWindow(monitor.Handle, 6);
        Application.DoEvents();
        Console.WriteLine($"Minimized: state={monitor.WindowState}, form={monitor.Size}, client={monitor.ClientSize}, video={video.Size}");
        var minimized = video.Size;
        ShowVideoTestWindow(monitor.Handle, 4);
        Application.DoEvents();
        Console.WriteLine($"Restored: state={monitor.WindowState}, form={monitor.Size}, client={monitor.ClientSize}, video={video.Size}");
        ShowVideoTestWindow(monitor.Handle, 0);
        if (minimized != original || video.Size != original)
            throw new Exception("Minimizing resized the embedded video host; restore must preserve its render target.");
        Console.WriteLine("PASS: video host dimensions retained while minimized and restored.");
        TestManualRestoreMinimization();
        TestMotionWithOverlays();
        TestPersistentForeground();
    }

    private static void TestNextBetaPresentation()
    {
#if STORE_PACKAGE
#if NEXT_BETA
        if (PackagedStartup.TaskId != "HomeCamMonitorNextBetaStartup") throw new Exception("Beta startup task identity is incorrect.");
#else
        if (PackagedStartup.TaskId != "HomeCamMonitorStartup") throw new Exception("Stable startup task identity changed.");
#endif
#endif
#if NEXT_BETA
        if (TaskbarIconProperties.WindowGroupId == "MarcinKulmaczewski.HomeCamMonitor.ThemedTaskbar")
            throw new Exception("Beta shares the stable Store taskbar group.");
        var initial = SettingsStore.CreateForNewInstallation();
        initial.MotionRetentionDays = 0;
        using (var monitor = new MonitorForm(initial))
        {
            // Handle creation alone must disable the transition, before Show.
            _ = monitor.Handle;
            if (monitor.VideoTransitionStatus != 0)
                throw new Exception($"Windows did not accept disabled camera transitions: {monitor.VideoTransitionStatus:X8}.");
        }
        using var hostForm = new Form { ClientSize = new Size(640, 360) };
        using var host = new Panel { Dock = DockStyle.Fill };
        using var child = new Panel { Bounds = new Rectangle(75, 30, 80, 40) };
        using var nested = new Panel { Bounds = new Rectangle(9, 8, 20, 15) };
        hostForm.Controls.Add(host); host.Controls.Add(child); child.Controls.Add(nested);
        _ = hostForm.Handle;
        _ = host.Handle;
        _ = child.Handle;
        _ = nested.Handle;
        NativeMethods.PrepareVideoChildren(host.Handle);
        if (!GetVideoTestRect(child.Handle, out var rect)) throw new Exception("Cannot read native video size.");
        var actual = host.RectangleToClient(Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom));
        if (actual != host.ClientRectangle || nested.Bounds != new Rectangle(9, 8, 20, 15))
            throw new Exception($"Native video host sizing is wrong or nested GPU layout changed: actual={actual}, host={host.ClientRectangle}, nested={nested.Bounds}.");
        Console.WriteLine("PASS: transitions disabled before showing camera; native video child fills host; nested layout retained; separate Store/Beta group.");
#else
        if (TaskbarIconProperties.WindowGroupId != "MarcinKulmaczewski.HomeCamMonitor.ThemedTaskbar")
            throw new Exception("Stable Store taskbar group changed.");
        Console.WriteLine("PASS: stable Store taskbar group unchanged.");
#endif
    }
    private static void AssertAbove(Form monitor, Form editor)
    {
        var window = monitor.Handle;
        for (int i = 0; i < 2048 && window != IntPtr.Zero; i++)
        {
            window = NextWindowBehind(window, 2);
            if (window == editor.Handle) return;
        }
        throw new Exception("Editor is above monitor.");
    }

    private static void TestMotionWithOverlays()
    {
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var settings = new Settings
        {
            AlwaysOnTop = false, MotionDetectionEnabled = true, MinimizeWhenInactive = true,
            ManualRestoreKeepForeground = true, MinimizeAfterManualRestore = true,
            DismissMotionForegroundOnOutsideClick = false, BringToForegroundOnMotion = true,
            ManualRestoreSeconds = 10, MotionForegroundSeconds = 10,
            Cameras = [new CameraEntry { Name = "Motion", StreamUrl = "rtsp://127.0.0.1/test", Active = true, MotionEnabled = true }]
        };
        var area = Screen.PrimaryScreen!.WorkingArea;
        using var monitor = new MonitorForm(settings) { Bounds = new Rectangle(area.Left, area.Top, 480, 270) };
        using var editor = new Form { StartPosition = FormStartPosition.Manual, Bounds = monitor.Bounds };
        ShowVideoTestWindow(monitor.Handle, 4);
        var type = typeof(MonitorForm);
        type.GetField("dragSurface", hidden)!.SetValue(monitor, new DragSurfaceForm(monitor) { Owner = monitor, Bounds = monitor.Bounds });
        type.GetField("toolbar", hidden)!.SetValue(monitor, new ToolbarForm(monitor) { Owner = monitor });
        type.GetMethod("CreateResizeGrips", hidden)!.Invoke(monitor, null);
        type.GetField("motionIndicator", hidden)!.SetValue(monitor, new MotionIndicatorForm { Owner = monitor });
        type.GetMethod("PositionOverlays", hidden)!.Invoke(monitor, null);
        var controls = (System.Windows.Forms.Timer)type.GetField("controlsTimer", hidden)!.GetValue(monitor)!;
        controls.Start();
        editor.Show();
        for (int i = 0; i < 12; i++)
        {
            if (i % 2 == 0) monitor.MinimizeWindow();
            else type.GetMethod("MinimizeAfterMotion", hidden)!.Invoke(monitor, null);
            Pump(180);
            editor.Activate();
            type.GetMethod("HandleMotion", hidden)!.Invoke(monitor, ["Motion", false]);
            Pump(300);
            editor.BringToFront();
            Pump(i == 11 ? 8300 : 140);

            if ((NativeMethods.GetWindowStyle(monitor.Handle, -20) & 8) == 0)
                throw new Exception($"Overlays demoted monitor on restore {i}, managed={monitor.TopMost}, owned={monitor.OwnedForms.Length}.");
            AssertAbove(monitor, editor);
        }
        Console.WriteLine("PASS: motion with toolbar, drag surface, indicator and resize grips.");
    }

    private static void TestPersistentForeground()
    {
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var area = Screen.PrimaryScreen!.WorkingArea;
        var settings = new Settings
        {
            AlwaysOnTop = false, MotionDetectionEnabled = true, MinimizeWhenInactive = true,
            Cameras = [new CameraEntry { Name = "Motion", StreamUrl = "rtsp://127.0.0.1/test", Active = true, MotionEnabled = true }]
        };
        using var monitor = new MonitorForm(settings) { Bounds = new Rectangle(area.Left, area.Top, 320, 180) };
        using var editor = new Form { StartPosition = FormStartPosition.Manual,
            Bounds = new Rectangle(area.Right - 260, area.Top, 260, 180) };
        ShowVideoTestWindow(monitor.Handle, 4);
        editor.Show();

        var motion = typeof(MonitorForm).GetMethod("HandleMotion", hidden)!;
        var mouse = typeof(MonitorForm).GetMethod("OnMotionMouse", hidden)!;
        var timer = (System.Windows.Forms.Timer)typeof(MonitorForm).GetField("motionRestoreTimer", hidden)!.GetValue(monitor)!;
        var manual = (System.Windows.Forms.Timer)typeof(MonitorForm).GetField("manualRestoreTimer", hidden)!.GetValue(monitor)!;
        var controls = (System.Windows.Forms.Timer)typeof(MonitorForm).GetField("controlsTimer", hidden)!.GetValue(monitor)!;
        var point = Marshal.AllocHGlobal(Marshal.SizeOf<Point>());
        try
        {
            var editorBounds = editor.Bounds;
            Marshal.StructureToPtr(editor.PointToScreen(new Point(20, 20)), point, false);
            controls.Start();
            monitor.MinimizeWindow();
            settings.DismissMotionForegroundOnOutsideClick = false;
            settings.ManualRestoreKeepForeground = false;
            settings.MinimizeAfterManualRestore = false;
            settings.BringToForegroundOnMotion = false;
            ShowVideoTestWindow(monitor.Handle, 9);
            Pump(350);
            editor.Bounds = new Rectangle(area.Left, area.Top, 450, 300);
            Marshal.StructureToPtr(editor.PointToScreen(new Point(420, 20)), point, false);
            editor.Activate();
            editor.BringToFront();
            mouse.Invoke(monitor, [0, (IntPtr)0x0201, point]);
            Pump(400);
            if (!monitor.TopMost || (NativeMethods.GetWindowStyle(monitor.Handle, -20) & 8) == 0 ||
                timer.Enabled || manual.Enabled || monitor.WindowState == FormWindowState.Minimized)
                throw new Exception($"Unpinned: top={monitor.TopMost} native={NativeMethods.GetWindowStyle(monitor.Handle,-20):X} manual={manual.Enabled} motion={timer.Enabled} editor={NativeMethods.GetForegroundWindow()==editor.Handle} state={monitor.WindowState}");
            AssertAbove(monitor, editor);
            // No single frame may be demoted between two toolbar ticks.
            foreach (var target in new[] { new IntPtr(-2), NativeMethods.HwndBottom })
            {
                NativeMethods.SetWindowPos(monitor.Handle, target, 0, 0, 0, 0,
                    NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);
                if ((NativeMethods.GetWindowStyle(monitor.Handle, -20) & 8) == 0)
                    throw new Exception("Window lost topmost before the next timer tick.");
                AssertAbove(monitor, editor);
            }
            Console.WriteLine("PASS: no transient demotion between timer ticks.");
            // Another topmost editor can cover the monitor without clearing WS_EX_TOPMOST.
            editor.TopMost = true;
            editor.BringToFront();
            AssertAbove(editor, monitor);
            if ((NativeMethods.GetWindowStyle(monitor.Handle, -20) & 8) == 0)
                throw new Exception("Test setup lost the native topmost flag.");
            var focus = NativeMethods.GetForegroundWindow();
            Pump(550);
            AssertAbove(monitor, editor);
            if (NativeMethods.GetForegroundWindow() == monitor.Handle && focus != monitor.Handle)
                throw new Exception("Reordering activated the monitor.");
            editor.TopMost = false;
            Console.WriteLine("PASS: recovered from overlapping topmost editor.");
            settings.BringToForegroundOnMotion = true;
            settings.MinimizeWhenInactive = true;
            settings.MotionForegroundSeconds = 20;
            settings.ManualRestoreKeepForeground = true;
            settings.MinimizeAfterManualRestore = true;
            settings.ManualRestoreSeconds = 10;
            monitor.MinimizeWindow();
            motion.Invoke(monitor, ["Motion", false]);
            Pump(10500);
            editor.TopMost = true;
            editor.BringToFront();
            mouse.Invoke(monitor, [0, (IntPtr)0x0201, point]);
            Pump(1250);
            AssertAbove(monitor, editor);
            if (manual.Enabled || !timer.Enabled || timer.Interval != 20000 ||
                monitor.WindowState == FormWindowState.Minimized)
                throw new Exception("Foreground lost after manual deadline during motion.");
            editor.TopMost = false;
            Console.WriteLine("PASS: overlapping editor after 10s of 20s motion.");
            settings.ManualRestoreKeepForeground = false;
            settings.MinimizeAfterManualRestore = false;
            editor.Bounds = editorBounds;
            Marshal.StructureToPtr(editor.PointToScreen(new Point(20, 20)), point, false);
            settings.BringToForegroundOnMotion = true;
            settings.MinimizeWhenInactive = false;
            motion.Invoke(monitor, ["Motion", false]);
            typeof(MonitorForm).GetMethod("FinishMotionForeground", hidden)!.Invoke(monitor, [false]);
            if (!monitor.TopMost || timer.Enabled) throw new Exception("Motion expiry unpinned the monitor.");
            motion.Invoke(monitor, ["Motion", false]);
            monitor.RegisterUserInteraction();
            if (!monitor.TopMost || timer.Enabled) throw new Exception("Interaction unpinned the monitor.");
            Console.WriteLine("PASS: pinned without timers, after outside click, expiry and interaction.");
            // Activation can arrive before the queued restore callback.
            typeof(MonitorForm).GetMethod("MinimizeAfterMotion", hidden)!.Invoke(monitor, null);
            ShowVideoTestWindow(monitor.Handle, 9);
            typeof(MonitorForm).GetMethod("RestoreFromBackground", hidden)!.Invoke(monitor, null);
            if ((NativeMethods.GetWindowStyle(monitor.Handle, -20) & 8) == 0)
                throw new Exception("Fast restore within one second sent pinned monitor behind editor.");
            Pump(200);
            AssertAbove(monitor, editor);
            Console.WriteLine("PASS: immediate restore after motion minimization.");
            var delays = new[] { 0, 5, 35, 90, 145, 155, 310, 505, 995, 1010 };
            for (int i = 0; i < 50; i++)
            {
                typeof(MonitorForm).GetMethod("MinimizeAfterMotion", hidden)!.Invoke(monitor, null);
                int delay = delays[i % delays.Length];
                if (delay > 0) Pump(delay);
                motion.Invoke(monitor, ["Motion", false]);
                editor.BringToFront();
                mouse.Invoke(monitor, [0, (IntPtr)0x0201, point]);
                NativeMethods.SetWindowPos(monitor.Handle, new IntPtr(-2), 0, 0, 0, 0,
                    NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);
                if ((NativeMethods.GetWindowStyle(monitor.Handle, -20) & 8) == 0)
                    throw new Exception($"Transient loss on cycle {i}, delay {delay} ms.");
                Pump(30);
                if (!timer.Enabled || manual.Enabled || monitor.WindowState == FormWindowState.Minimized)
                    throw new Exception($"Unexpected minimization on cycle {i}, delay {delay} ms.");
                AssertAbove(monitor, editor);
            }
            Console.WriteLine("PASS: 50 motion restores and simulated outside clicks at 0–1010 ms.");
            settings.MinimizeWhenInactive = true;

            settings.DismissMotionForegroundOnOutsideClick = true;
            motion.Invoke(monitor, ["Motion", false]);
            mouse.Invoke(monitor, [0, (IntPtr)0x0201, point]);
            Pump(400);
            if (monitor.TopMost || (NativeMethods.GetWindowStyle(monitor.Handle, -20) & 8) != 0)
                throw new Exception("Checked outside-click option failed to dismiss.");
            Console.WriteLine("PASS: checked outside-click sends window back.");
        }
        finally { Marshal.FreeHGlobal(point); }
    }

    private static void TestManualRestoreMinimization()
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var settings = SettingsStore.CreateForNewInstallation();
        settings.MotionRetentionDays = 0;
        settings.AlwaysOnTop = false;
        if (!settings.ManualRestoreKeepForeground) throw new Exception("Manual foreground must default to enabled.");
        settings.ManualRestoreKeepForeground = false;
        settings.Width = 640; settings.Height = 360;
        using var monitor = new MonitorForm(settings);
        var timer = (System.Windows.Forms.Timer)typeof(MonitorForm).GetField("manualRestoreTimer", flags)!.GetValue(monitor)!;
        void Arm() => typeof(MonitorForm).GetMethod("ArmManualRestoreTimer", flags)!.Invoke(monitor, null);
        void Tick(bool pointerInside = false) => monitor.CheckManualRestoreTimeout(pointerInside);
        ShowVideoTestWindow(monitor.Handle, 4);
        Arm();
        if (timer.Enabled) throw new Exception("Manual minimization must default to disabled.");
        settings.MinimizeAfterManualRestore = true;
        settings.ManualRestoreKeepForeground = true;
        settings.ManualRestoreSeconds = 7;
        ShowVideoTestWindow(monitor.Handle, 6);
        ShowVideoTestWindow(monitor.Handle, 9);
        Application.DoEvents();
        if (!timer.Enabled || timer.Interval != 7000 || !monitor.TopMost || (NativeMethods.GetWindowStyle(monitor.Handle, -20) & 8) == 0) throw new Exception("Taskbar restore did not arm manual timeout.");

        try
        {

            monitor.ToggleFullscreen();
            Tick(false);
            if (!timer.Enabled || monitor.WindowState == FormWindowState.Minimized)
                throw new Exception("Manual timeout minimized fullscreen.");
            monitor.ToggleFullscreen();
            Tick(true);
            if (!timer.Enabled || !monitor.TopMost || monitor.WindowState == FormWindowState.Minimized) throw new Exception("Pointer inside must postpone minimization.");
            monitor.RegisterUserInteraction();
            if (!timer.Enabled || !monitor.TopMost) throw new Exception("Interaction must retain foreground and restart the manual timeout.");
            settings.AlwaysOnTop = true;
            Tick();
            if (timer.Enabled || monitor.WindowState == FormWindowState.Minimized) throw new Exception("Always on top must prevent minimization.");
            settings.AlwaysOnTop = false;
            Arm();

            Tick();
            if (monitor.WindowState != FormWindowState.Minimized || timer.Enabled || monitor.TopMost) throw new Exception("Expired manual timeout must minimize.");
            // The outside-click option is off. Expiring a timer must not unpin the window.
            settings.MinimizeAfterManualRestore = false;
            ShowVideoTestWindow(monitor.Handle, 9);
            Application.DoEvents();
            if (!monitor.TopMost) throw new Exception("Foreground-only option did not keep window on top.");
            Tick();
            if (!monitor.TopMost || (NativeMethods.GetWindowStyle(monitor.Handle, -20) & 8) == 0 || monitor.WindowState == FormWindowState.Minimized)
                throw new Exception("Foreground-only expiry unpinned the window.");
            // Minimization also remains usable with foreground explicitly disabled.
            settings.ManualRestoreKeepForeground = false;
            settings.MinimizeAfterManualRestore = true;
            ShowVideoTestWindow(monitor.Handle, 6);
            ShowVideoTestWindow(monitor.Handle, 9);
            Application.DoEvents();
            if (!monitor.TopMost || !timer.Enabled) throw new Exception("Outside-click protection must coexist with the minimization timer.");
            Tick();
            if (monitor.WindowState != FormWindowState.Minimized) throw new Exception("Minimization without foreground failed.");
            var copy = System.Text.Json.JsonSerializer.Deserialize<Settings>(System.Text.Json.JsonSerializer.Serialize(settings))!;
            if (!copy.MinimizeAfterManualRestore || copy.ManualRestoreSeconds != 7 || copy.ManualRestoreKeepForeground) throw new Exception("Manual timeout settings did not round-trip.");
            if (!SettingsReset.Apply(settings, SettingsResetScope.Display).ManualRestoreKeepForeground) throw new Exception("Display reset must enable default foreground protection.");
            if (SettingsReset.Apply(settings, SettingsResetScope.Display).MinimizeAfterManualRestore) throw new Exception("Display reset must clear manual timeout.");
        }
        finally { ShowVideoTestWindow(monitor.Handle, 0); }
        Console.WriteLine("PASS: optional manual timeout, restore, pointer protection, interaction, always-on-top, minimization and settings persistence.");
    }
}
