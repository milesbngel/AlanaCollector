using System.IO;
using System.Runtime.InteropServices;

namespace Alana;

internal static class ShellFileMove
{
    private const uint Silent = 0x0004;
    private const uint RenameOnCollision = 0x0008;
    private const uint NoErrorUi = 0x0400;
    private const uint NoConnectedElements = 0x2000;
    private const uint EarlyFailure = 0x00100000;
    private const uint PreserveFileExtensions = 0x00200000;
    private const uint FileSystemPath = 0x80058000;
    private static readonly Guid FileOperationClass = new("3AD05575-8857-4850-9277-11B85BDB8E09");

    public static string Move(string source, string directory, nint owner)
    {
        IShellItem? from = null;
        IShellItem? to = null;
        IFileOperation? operation = null;
        try
        {
            var itemId = typeof(IShellItem).GUID;
            Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(source, 0, in itemId, out from));
            Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(directory, 0, in itemId, out to));
            var sink = new MoveProgress(directory);
            operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(FileOperationClass, true)!)!;
            Marshal.ThrowExceptionForHR(operation.SetOperationFlags(Silent | RenameOnCollision |
                NoErrorUi | NoConnectedElements | EarlyFailure | PreserveFileExtensions));
            if (owner != 0)
                Marshal.ThrowExceptionForHR(operation.SetOwnerWindow(owner));
            Marshal.ThrowExceptionForHR(operation.MoveItem(from, to, null, sink));

            int result = operation.PerformOperations();
            int abortResult = operation.GetAnyOperationsAborted(out bool aborted);
            if (sink.Result is < 0)
                CheckMoveResult(sink.Result.Value);
            CheckMoveResult(result);
            Marshal.ThrowExceptionForHR(abortResult);
            if (aborted)
                throw new IOException("Windows 已中止本次移动。");
            if (sink.Destination is null)
                throw new IOException("Windows 未返回移动后的文件路径。");
            return sink.Destination;
        }
        finally
        {
            if (operation is not null)
                Marshal.ReleaseComObject(operation);
            if (to is not null)
                Marshal.ReleaseComObject(to);
            if (from is not null)
                Marshal.ReleaseComObject(from);
        }
    }

    private static void CheckMoveResult(int result)
    {
        string? reason = unchecked((uint)result) switch
        {
            0x80270000 or 0x80270001 => "Windows 已取消文件移动。",
            0x80270002 or 0x80270021 or 0x80270022 or 0x80070005 => "没有移动该文件所需的权限。",
            0x80270023 or 0x80270024 or 0x80070002 or 0x80070003 => "源文件或目标目录已不可用。",
            0x80270027 or 0x80270028 or 0x80070020 => "源文件或目标文件正在被其他程序使用。",
            0x80270032 or 0x80270033 or 0x80070070 => "目标磁盘空间不足。",
            _ => null
        };
        if (reason is not null)
            throw new IOException(reason, result);
        Marshal.ThrowExceptionForHR(result);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(
        string path, nint bindContext, in Guid interfaceId, out IShellItem item);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItem
    {
        [PreserveSig] int BindToHandler(nint bindContext, in Guid handler, in Guid interfaceId, out nint result);
        [PreserveSig] int GetParent(out IShellItem parent);
        [PreserveSig] int GetDisplayName(uint format, out nint name);
        [PreserveSig] int GetAttributes(uint mask, out uint attributes);
        [PreserveSig] int Compare(IShellItem other, uint hint, out int order);
    }

    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        [PreserveSig] int Advise(IFileOperationProgressSink sink, out uint cookie);
        [PreserveSig] int Unadvise(uint cookie);
        [PreserveSig] int SetOperationFlags(uint flags);
        [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        [PreserveSig] int SetProgressDialog(nint dialog);
        [PreserveSig] int SetProperties(nint properties);
        [PreserveSig] int SetOwnerWindow(nint owner);
        [PreserveSig] int ApplyPropertiesToItem(IShellItem item);
        [PreserveSig] int ApplyPropertiesToItems(nint items);
        [PreserveSig] int RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, IFileOperationProgressSink sink);
        [PreserveSig] int RenameItems(nint items, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int MoveItem(IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, IFileOperationProgressSink sink);
        [PreserveSig] int MoveItems(nint items, IShellItem folder);
        [PreserveSig] int CopyItem(IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, IFileOperationProgressSink sink);
        [PreserveSig] int CopyItems(nint items, IShellItem folder);
        [PreserveSig] int DeleteItem(IShellItem item, IFileOperationProgressSink sink);
        [PreserveSig] int DeleteItems(nint items);
        [PreserveSig] int NewItem(IShellItem folder, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.LPWStr)] string? template, IFileOperationProgressSink sink);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComImport, Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int result);
        [PreserveSig] int PreRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int PostRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
        [PreserveSig] int PreMoveItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name);
        [PreserveSig] int PostMoveItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, int result, IShellItem? created);
        [PreserveSig] int PreCopyItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name);
        [PreserveSig] int PostCopyItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, int result, IShellItem? created);
        [PreserveSig] int PreDeleteItem(uint flags, IShellItem item);
        [PreserveSig] int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created);
        [PreserveSig] int PreNewItem(uint flags, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int PostNewItem(uint flags, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.LPWStr)] string? template, uint attributes, int result, IShellItem? created);
        [PreserveSig] int UpdateProgress(uint total, uint completed);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class MoveProgress(string directory) : IFileOperationProgressSink
    {
        public int? Result { get; private set; }
        public string? Destination { get; private set; }

        public int PostMoveItem(uint flags, IShellItem item, IShellItem folder, string? name, int result, IShellItem? created)
        {
            Result = result;
            // A completed operation can have a nonzero success HRESULT.
            if (result >= 0 && created is not null)
            {
                int displayResult = created.GetDisplayName(FileSystemPath, out nint path);
                try
                {
                    if (displayResult == 0 && path != 0)
                        Destination = Marshal.PtrToStringUni(path);
                    else if (!string.IsNullOrWhiteSpace(name))
                        Destination = Path.Combine(directory, name);
                }
                finally
                {
                    Marshal.FreeCoTaskMem(path);
                }
            }

            return 0;
        }

        public int StartOperations() => 0;
        public int FinishOperations(int result) => 0;
        public int PreRenameItem(uint flags, IShellItem item, string name) => 0;
        public int PostRenameItem(uint flags, IShellItem item, string name, int result, IShellItem? created) => 0;
        public int PreMoveItem(uint flags, IShellItem item, IShellItem folder, string? name) => 0;
        public int PreCopyItem(uint flags, IShellItem item, IShellItem folder, string? name) => 0;
        public int PostCopyItem(uint flags, IShellItem item, IShellItem folder, string? name, int result, IShellItem? created) => 0;
        public int PreDeleteItem(uint flags, IShellItem item) => 0;
        public int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created) => 0;
        public int PreNewItem(uint flags, IShellItem folder, string name) => 0;
        public int PostNewItem(uint flags, IShellItem folder, string name, string? template, uint attributes, int result, IShellItem? created) => 0;
        public int UpdateProgress(uint total, uint completed) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }
}
