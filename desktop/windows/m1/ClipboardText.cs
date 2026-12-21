using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Interop;

namespace ProxyPortManager
{
    internal sealed partial class DesktopApp
    {
        int copyRequest;

        async void CopyText(string value, string success)
        {
            int request = ++copyRequest;
            var owner = new WindowInteropHelper(MainWindow).Handle;
            if (owner == IntPtr.Zero || String.IsNullOrEmpty(value) || value.IndexOf('\0') >= 0)
            {
                Notice("无法复制，请检查窗口和复制内容。", true);
                return;
            }

            // Keep the dispatcher responsive while another application holds the clipboard.
            for (int attempt = 0; attempt <= 20; attempt++)
            {
                if (attempt > 0) await Task.Delay(50);
                if (request != copyRequest || quitting || closed) return;
                if (!ClipboardText.OpenClipboard(owner)) continue;

                bool copied;
                try { copied = ClipboardText.Write(value); }
                finally { ClipboardText.CloseClipboard(); }
                Notice(copied ? success : "写入剪贴板失败，请重试。", !copied);
                return;
            }
            Notice("无法打开剪贴板，请关闭占用剪贴板的程序后重试。", true);
        }
    }

    // Publish plain Unicode text directly, without a second OLE flush after the copy.
    internal static class ClipboardText
    {
        const uint UnicodeText = 13, Moveable = 2;

        [DllImport("user32.dll")] internal static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll")] internal static extern bool CloseClipboard();
        [DllImport("user32.dll")] static extern bool EmptyClipboard();
        [DllImport("user32.dll")] static extern IntPtr SetClipboardData(uint format, IntPtr data);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr memory);
        [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr memory);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr memory);

        internal static bool Write(string value)
        {
            var text = (value + '\0').ToCharArray();
            var memory = GlobalAlloc(Moveable, (UIntPtr)(text.Length * sizeof(char)));
            if (memory == IntPtr.Zero) return false;
            try
            {
                var address = GlobalLock(memory);
                if (address == IntPtr.Zero) return false;
                try { Marshal.Copy(text, 0, address, text.Length); }
                finally { GlobalUnlock(memory); }

                if (!EmptyClipboard() || SetClipboardData(UnicodeText, memory) == IntPtr.Zero) return false;
                memory = IntPtr.Zero; // Windows owns the buffer after SetClipboardData succeeds.
                return true;
            }
            finally
            {
                if (memory != IntPtr.Zero) GlobalFree(memory);
            }
        }
    }
}
