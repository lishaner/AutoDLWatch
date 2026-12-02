using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AutoDLWatch
{
    internal sealed class TaskbarAlert : IDisposable
    {
        internal static readonly int ButtonCreatedMessage = RegisterWindowMessage("TaskbarButtonCreated");
        private const uint FlashTaskbarUntilForeground = 2 | 12;

        private readonly Form window;
        private readonly Icon normalIcon;
        private readonly Icon redIcon = DrawIcon(32);
        private readonly Icon redBadge = DrawIcon(16);
        private readonly Timer blink = new Timer { Interval = 650 };
        private ITaskbarList3 taskbar;
        private bool red;
        private bool disposed;
        private int foregroundTicks;
        private string description;

        internal TaskbarAlert(Form window)
        {
            this.window = window;
            normalIcon = window.Icon;
            blink.Tick += (sender, args) =>
            {
                if (foregroundTicks > 0 && --foregroundTicks == 0)
                    Clear();
                else
                    ShowFrame(!red);
            };
        }

        internal void AttachTaskbar()
        {
            if (disposed)
                return;

            ReleaseTaskbar();
            try
            {
                taskbar = (ITaskbarList3)new TaskbarList();
                if (taskbar.HrInit() < 0)
                    ReleaseTaskbar();
            }
            catch (COMException)
            {
                ReleaseTaskbar();
            }
            if (blink.Enabled)
                ShowFrame(red);
        }

        internal void Begin(string message)
        {
            if (disposed)
                return;

            description = message;
            foregroundTicks = window.WindowState != FormWindowState.Minimized && GetForegroundWindow() == window.Handle ? 4 : 0;
            blink.Stop();
            blink.Start();
            ShowFrame(true);
            if (blink.Enabled)
                FlashNative(FlashTaskbarUntilForeground);
        }

        internal void Clear()
        {
            if (disposed || (!blink.Enabled && !red))
                return;

            blink.Stop();
            ShowFrame(false);
            FlashNative(0);
        }

        private void ShowFrame(bool on)
        {
            red = on;
            window.Icon = on ? redIcon : normalIcon;
            if (taskbar == null || !window.IsHandleCreated)
                return;
            try
            {
                if (taskbar.SetOverlayIcon(window.Handle, on ? redBadge.Handle : IntPtr.Zero, on ? description : null) < 0)
                    ReleaseTaskbar();
            }
            catch (COMException)
            {
                ReleaseTaskbar();
            }
        }

        private void FlashNative(uint flags)
        {
            if (!window.IsHandleCreated)
                return;

            var request = new FlashInformation
            {
                Size = (uint)Marshal.SizeOf(typeof(FlashInformation)),
                Window = window.Handle,
                Flags = flags
            };
            FlashWindowEx(ref request);
        }

        private static Icon DrawIcon(int size)
        {
            using (var bitmap = new Bitmap(size, size))
            using (var canvas = Graphics.FromImage(bitmap))
            using (var redBrush = new SolidBrush(Color.FromArgb(211, 24, 43)))
            {
                canvas.SmoothingMode = SmoothingMode.AntiAlias;
                canvas.FillEllipse(redBrush, 1, 1, size - 2, size - 2);
                canvas.FillRectangle(Brushes.White, size * 0.44F, size * 0.24F, size * 0.12F, size * 0.29F);
                canvas.FillEllipse(Brushes.White, size * 0.43F, size * 0.68F, size * 0.14F, size * 0.14F);
                IntPtr handle = bitmap.GetHicon();
                try
                {
                    return (Icon)Icon.FromHandle(handle).Clone();
                }
                finally
                {
                    DestroyIcon(handle);
                }
            }
        }

        private void ReleaseTaskbar()
        {
            if (taskbar != null)
            {
                Marshal.ReleaseComObject(taskbar);
                taskbar = null;
            }
        }

        public void Dispose()
        {
            if (disposed)
                return;

            Clear();
            disposed = true;
            blink.Dispose();
            redIcon.Dispose();
            redBadge.Dispose();
            ReleaseTaskbar();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FlashInformation
        {
            internal uint Size;
            internal IntPtr Window;
            internal uint Flags;
            internal uint Count;
            internal uint Timeout;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegisterWindowMessage(string name);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FlashWindowEx(ref FlashInformation request);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr icon);

        [ComImport, Guid("56FDF344-FD6D-11D0-958A-006097C9A090")]
        private class TaskbarList { }

        [ComImport, Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITaskbarList3
        {
            [PreserveSig] int HrInit();
            [PreserveSig] int AddTab(IntPtr window);
            [PreserveSig] int DeleteTab(IntPtr window);
            [PreserveSig] int ActivateTab(IntPtr window);
            [PreserveSig] int SetActiveAlt(IntPtr window);
            [PreserveSig] int MarkFullscreenWindow(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
            [PreserveSig] int SetProgressValue(IntPtr window, ulong completed, ulong total);
            [PreserveSig] int SetProgressState(IntPtr window, uint flags);
            [PreserveSig] int RegisterTab(IntPtr tab, IntPtr window);
            [PreserveSig] int UnregisterTab(IntPtr tab);
            [PreserveSig] int SetTabOrder(IntPtr tab, IntPtr before);
            [PreserveSig] int SetTabActive(IntPtr tab, IntPtr window, uint reserved);
            [PreserveSig] int ThumbBarAddButtons(IntPtr window, uint count, IntPtr buttons);
            [PreserveSig] int ThumbBarUpdateButtons(IntPtr window, uint count, IntPtr buttons);
            [PreserveSig] int ThumbBarSetImageList(IntPtr window, IntPtr images);
            [PreserveSig] int SetOverlayIcon(IntPtr window, IntPtr icon, [MarshalAs(UnmanagedType.LPWStr)] string description);
        }
    }
}
