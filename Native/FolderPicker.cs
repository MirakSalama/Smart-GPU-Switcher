using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace SmartGpu
{
    internal static class FolderPicker
    {
        // IFileOpenDialog inherits these slots from IFileDialog.
        [ComImport, Guid("d57c7288-d4ad-4768-be02-9d969532d960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface OpenDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(uint count, IntPtr types); void SetFileTypeIndex(uint index); void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie); void Unadvise(uint cookie);
            void SetOptions(uint options); void GetOptions(out uint options);
            void SetDefaultFolder(IntPtr folder); void SetFolder(IntPtr folder); void GetFolder(out IntPtr folder);
            void GetCurrentSelection(out IntPtr item); void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName(out IntPtr name); void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string text); void GetResult(out ShellItem item);
        }
        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ShellItem
        {
            void BindToHandler(IntPtr ctx, ref Guid handler, ref Guid iid, out IntPtr value);
            void GetParent(out ShellItem parent);
            void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string path);
        }
        internal static string Choose(Window owner)
        {
            var picker = (OpenDialog)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("dc1c5a9c-e88a-4dde-a5a1-60f82a20aef7")));
            try {
                uint options; picker.GetOptions(out options);
                picker.SetOptions(options | 0x20 | 0x40 | 0x800 | 0x8);
                picker.SetTitle("Add an app, game or games library folder");
                picker.SetOkButtonLabel("Add folder");
                int result = picker.Show(new WindowInteropHelper(owner).Handle);
                if (result == unchecked((int)0x800704c7)) return null;
                Marshal.ThrowExceptionForHR(result);
                ShellItem item; picker.GetResult(out item);
                try { string path; item.GetDisplayName(0x80058000, out path); return path; }
                finally { Marshal.ReleaseComObject(item); }
            } finally { Marshal.ReleaseComObject(picker); }
        }
    }
}
