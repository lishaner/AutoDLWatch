using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AutoDLWatch
{
    internal sealed class TaskbarAlert : IDisposable
    {
        private const uint FlashTaskbarUntilForeground = 2 | 12;

        private readonly Form window;
        private readonly Icon normalIcon;
        private readonly Icon alertIcon;
        private readonly Timer foregroundExpiry = new Timer { Interval = 2600 };
        private bool active;
        private bool disposed;

        internal TaskbarAlert(Form window)
        {
            this.window = window;
            normalIcon = window.Icon;
            alertIcon = DrawBadge(normalIcon ?? SystemIcons.Application);
            foregroundExpiry.Tick += (sender, args) => Clear();
        }

        internal void Begin()
        {
            if (disposed)
                return;

            if (!active)
            {
                window.Icon = alertIcon;
                active = true;
            }

            foregroundExpiry.Stop();
            if (window.IsHandleCreated && window.WindowState != FormWindowState.Minimized && GetForegroundWindow() == window.Handle)
                foregroundExpiry.Start();

            FlashNative(FlashTaskbarUntilForeground);
        }

        internal void Clear()
        {
            if (disposed || !active)
                return;

            foregroundExpiry.Stop();
            window.Icon = normalIcon;
            active = false;
            FlashNative(0);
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

        private static Icon DrawBadge(Icon sourceIcon)
        {
            using (var source = sourceIcon.ToBitmap())
            using (var bitmap = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb))
            using (var canvas = Graphics.FromImage(bitmap))
            using (var outlineBrush = new SolidBrush(Color.FromArgb(155, 72, 12, 20)))
            using (var redBrush = new SolidBrush(Color.FromArgb(211, 24, 43)))
            {
                canvas.CompositingMode = CompositingMode.SourceCopy;
                canvas.DrawImageUnscaled(source, 0, 0);
                canvas.CompositingMode = CompositingMode.SourceOver;
                canvas.SmoothingMode = SmoothingMode.AntiAlias;
                canvas.PixelOffsetMode = PixelOffsetMode.HighQuality;

                float iconSize = Math.Min(bitmap.Width, bitmap.Height);
                float diameter = Math.Min(iconSize - 1, Math.Max(6, iconSize * 0.47F));
                float left = bitmap.Width - diameter - 0.5F;
                const float top = 0.5F;
                float outline = Math.Max(0.65F, iconSize * 0.025F);
                canvas.FillEllipse(outlineBrush, left, top, diameter, diameter);
                canvas.FillEllipse(redBrush, left + outline, top + outline, diameter - 2 * outline, diameter - 2 * outline);

                float centerX = left + diameter / 2;
                float barWidth = Math.Max(1.15F, diameter * 0.17F);
                canvas.FillRectangle(Brushes.White, centerX - barWidth / 2, top + diameter * 0.23F, barWidth, diameter * 0.38F);
                float dotSize = Math.Max(1.2F, diameter * 0.15F);
                canvas.FillEllipse(Brushes.White, centerX - dotSize / 2, top + diameter * 0.68F, dotSize, dotSize);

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

        public void Dispose()
        {
            if (disposed)
                return;

            Clear();
            disposed = true;
            foregroundExpiry.Dispose();
            alertIcon.Dispose();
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

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FlashWindowEx(ref FlashInformation request);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr icon);
    }
}
