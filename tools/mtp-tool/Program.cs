// MTP / Shell file operations without Explorer confirmation prompts.
// Uses IFileOperation with FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI |
// FOF_NOCONFIRMMKDIR on IShellItems built from PIDLs of Shell.Application
// FolderItem objects (MTP shell paths cannot be parsed by
// SHCreateItemFromParsingName, but FolderItems expose PIDLs).

using System.Runtime.InteropServices;

namespace MtpTool;

[ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItem
{
    void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
    void GetParent(out IShellItem ppsi);
    void GetDisplayName(uint sigdnName, out IntPtr ppszName);
    void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
    void Compare(IShellItem psi, uint hint, out int piOrder);
}

[ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IFileOperation
{
    [PreserveSig] int Advise(IntPtr pfops, out uint pdwCookie);
    [PreserveSig] int Unadvise(uint dwCookie);
    [PreserveSig] int SetOperationFlags(uint dwOperationFlags);
    [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string pszMessage);
    [PreserveSig] int SetProgressDialog(IntPtr popd);
    [PreserveSig] int SetProperties(IntPtr pproparray);
    [PreserveSig] int SetOwnerWindow(IntPtr hwndOwner);
    [PreserveSig] int ApplyPropertiesToItem(IShellItem psiItem);
    [PreserveSig] int ApplyPropertiesToItems(IntPtr punkItems);
    [PreserveSig] int RenameItem(IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, IntPtr pfopsItem);
    [PreserveSig] int RenameItems(IntPtr pUnkItems, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
    [PreserveSig] int MoveItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, IntPtr pfopsItem);
    [PreserveSig] int MoveItems(IntPtr punkItems, IShellItem psiDestinationFolder);
    [PreserveSig] int CopyItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszCopyName, IntPtr pfopsItem);
    [PreserveSig] int CopyItems(IntPtr punkItems, IShellItem psiDestinationFolder);
    [PreserveSig] int DeleteItem(IShellItem psiItem, IntPtr pfopsItem);
    [PreserveSig] int DeleteItems(IntPtr punkItems);
    [PreserveSig] int NewItem(IShellItem psiDestinationFolder, uint dwFileAttributes, [MarshalAs(UnmanagedType.LPWStr)] string pszName, [MarshalAs(UnmanagedType.LPWStr)] string pszTemplateName, IntPtr pfopsItem);
    [PreserveSig] int PerformOperations();
    [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool pfAnyOperationsAborted);
}

[ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItemArray
{
}

internal static class NativeMethods
{
    public const uint FOF_SILENT = 0x0004;
    public const uint FOF_NOCONFIRMATION = 0x0010;
    public const uint FOF_NOCONFIRMMKDIR = 0x0200;
    public const uint FOF_NOERRORUI = 0x0400;

    [DllImport("shell32.dll", PreserveSig = true)]
    public static extern int SHCreateShellItemArrayFromIDLists(
        uint cidl,
        IntPtr[] rgpidl,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemArray ppsiItemArray);

    public static readonly Guid CLSID_FileOperation = new("3ad05575-8857-4850-9277-11b85bdb8e09");
    public static readonly Guid IID_IShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    public static extern int SHCreateItemFromParsingName(
        string pszPath,
        IntPtr pbc,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);

    [DllImport("shell32.dll", PreserveSig = true)]
    public static extern int SHCreateItemFromIDList(
        IntPtr pidl,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);

    [DllImport("shell32.dll", PreserveSig = true)]
    public static extern int SHGetIDListFromObject(
        IntPtr punk,
        out IntPtr ppidl);

    [DllImport("shell32.dll")]
    public static extern void ILFree(IntPtr pidl);

    [DllImport("ole32.dll")]
    public static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

    [DllImport("ole32.dll")]
    public static extern void CoUninitialize();

    public static IShellItem LocalItemFromPath(string path)
    {
        var iid = IID_IShellItem;
        var hr = SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var item);
        if (hr < 0)
        {
            throw new COMException($"SHCreateItemFromParsingName('{path}') failed: 0x{hr:X8}", hr);
        }
        return item;
    }

    public static IShellItem ItemFromPidl(IntPtr pidl)
    {
        var iid = IID_IShellItem;
        var hr = SHCreateItemFromIDList(pidl, ref iid, out var item);
        if (hr < 0)
        {
            throw new COMException($"SHCreateItemFromIDList failed: 0x{hr:X8}", hr);
        }
        return item;
    }

    public static IShellItem ComObjectToShellItem(object comObject, string what)
    {
        IntPtr punk = Marshal.GetIUnknownForObject(comObject);
        try
        {
            var iid = IID_IShellItem;
            var hr = Marshal.QueryInterface(punk, in iid, out var shellItemPtr);
            if (hr >= 0)
            {
                try
                {
                    return (IShellItem)Marshal.GetObjectForIUnknown(shellItemPtr)!;
                }
                finally
                {
                    Marshal.Release(shellItemPtr);
                }
            }

            var hr2 = SHGetIDListFromObject(punk, out var pidl);
            if (hr2 < 0)
            {
                throw new COMException($"{what}: QI(IShellItem) failed 0x{hr:X8}; SHGetIDListFromObject failed 0x{hr2:X8}");
            }
            try
            {
                return ItemFromPidl(pidl);
            }
            finally
            {
                ILFree(pidl);
            }
        }
        finally
        {
            Marshal.Release(punk);
        }
    }

    public static IFileOperation CreateFileOperation(uint flags)
    {
        var type = Type.GetTypeFromCLSID(CLSID_FileOperation)
                   ?? throw new InvalidOperationException("CLSID_FileOperation not registered");
        var op = (IFileOperation)Activator.CreateInstance(type)!;
        CheckHr(op.SetOperationFlags(flags), "SetOperationFlags");
        CheckHr(op.SetOwnerWindow(IntPtr.Zero), "SetOwnerWindow");
        return op;
    }

    public static void CheckHr(int hr, string what)
    {
        if (hr < 0)
        {
            throw new COMException($"{what} failed: 0x{hr:X8}", hr);
        }
    }
}

internal static class Shell
{
    private static readonly Type ShellType = Type.GetTypeFromProgID("Shell.Application")
        ?? throw new InvalidOperationException("Shell.Application not registered");

    public static object CreateShell() => Activator.CreateInstance(ShellType)!;

    public static object GetDeviceItem(dynamic shell)
    {
        dynamic pc = shell.NameSpace(17);
        dynamic items = pc.Items();
        int count = items.Count;
        for (int i = 0; i < count; i++)
        {
            dynamic item = items.Item(i);
            if ((string)item.Name == "Switch")
            {
                return item;
            }
        }
        throw new InvalidOperationException("MTP device 'Switch' not found in My Computer");
    }

    public static object GetSdStorageItem(dynamic shell, object deviceItem)
    {
        dynamic ns = shell.NameSpace(((dynamic)deviceItem).Path);
        dynamic items = ns.Items();
        int count = items.Count;
        for (int i = 0; i < count; i++)
        {
            dynamic item = items.Item(i);
            var name = (string)item.Name;
            if (name.EndsWith("SD Card", StringComparison.Ordinal))
            {
                return item;
            }
        }
        throw new InvalidOperationException("MTP 'SD Card' storage not found");
    }

    /// <summary>Walks SD[customPath..] and returns the FolderItem of the last folder (or SD storage when path is empty).</summary>
    public static object GetFolderItem(dynamic shell, string[] segments)
    {
        object device = GetDeviceItem(shell);
        object storage = GetSdStorageItem(shell, device);
        if (segments.Length == 0)
        {
            return storage;
        }

        dynamic folder = ((dynamic)storage).GetFolder;
        object current = storage;
        foreach (var segment in segments)
        {
            dynamic items = folder.Items();
            int count = items.Count;
            object next = null!;
            for (int i = 0; i < count; i++)
            {
                dynamic item = items.Item(i);
                if ((bool)item.IsFolder && (string)item.Name == segment)
                {
                    next = (object)item;
                    break;
                }
            }
            if (next is null)
            {
                throw new FileNotFoundException($"folder '{segment}' not found under {string.Join('/', segments)}");
            }
            current = next;
            folder = ((dynamic)current).GetFolder;
        }
        return current;
    }

    public static object? GetFileItem(object folderItem, string name)
    {
        dynamic folder = ((dynamic)folderItem).GetFolder;
        dynamic items = folder.Items();
        int count = items.Count;
        for (int i = 0; i < count; i++)
        {
            dynamic item = items.Item(i);
            if (!(bool)item.IsFolder && (string)item.Name == name)
            {
                return (object)item;
            }
        }
        return null;
    }

    public static string[] ListFolder(object folderItem)
    {
        dynamic folder = ((dynamic)folderItem).GetFolder;
        dynamic items = folder.Items();
        int count = items.Count;
        var result = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            dynamic item = items.Item(i);
            result.Add((string)item.Name);
        }
        return result.ToArray();
    }
}

internal static class Program
{
    private static readonly uint SafeFlags =
        NativeMethods.FOF_SILENT | NativeMethods.FOF_NOCONFIRMATION |
        NativeMethods.FOF_NOCONFIRMMKDIR | NativeMethods.FOF_NOERRORUI;

    private static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            Console.Error.WriteLine("""
                Usage (targets the SD card storage of the Switch MTP device):
                  mtp-tool ls [--path switch/StardewMAPI-nx]
                  mtp-tool delete <path> [--recycle]        e.g. delete switch/StardewMAPI-nx/foo.nro
                  mtp-tool delete-dir <folder>              recursively delete the files in an SD folder
                  mtp-tool copy <localFile> <destFolder> [name]
                  mtp-tool copy-list <destFolder> <listFile>  batch copy (one local file path per line)
                  mtp-tool copy-dir <localDir> <destFolder> [name]   recursive directory copy
                  mtp-tool mkdir <path>                     e.g. mkdir switch/StardewMAPI-nx/foo
                  mtp-tool rename <path> <newName>
                  mtp-tool move <srcPath> <destFolder>
                Flags used: FOF_SILENT | FOF_NOCONFIRMATION | FOF_NOCONFIRMMKDIR | FOF_NOERRORUI
                """);
            return 2;
        }

        NativeMethods.CoInitializeEx(IntPtr.Zero, 0x2 /* COINIT_APARTMENTTHREADED */);
        try
        {
            dynamic shell = Shell.CreateShell();
            return args[0].ToLowerInvariant() switch
            {
                "ls" => Ls(shell, args[1..]),
                "delete" => Delete(shell, args[1..]),
                "delete-dir" => DeleteDir(shell, args[1..]),
                "copy" => Copy(shell, args[1..]),
                "copy-list" => CopyList(shell, args[1..]),
                "copy-dir" => CopyDir(shell, args[1..]),
                "mkdir" => MkDir(shell, args[1..]),
                "rename" => Rename(shell, args[1..]),
                "move" => Move(shell, args[1..]),
                "probe" => Probe(shell, args[1..]),
                _ => Unknown(args[0]),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"error: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
        finally
        {
            NativeMethods.CoUninitialize();
        }
    }

    private static string[] ParsePath(string path) =>
        path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);

    private static int Unknown(string cmd)
    {
        Console.Error.WriteLine($"unknown command: {cmd}");
        return 2;
    }

    private static int Ls(dynamic shell, string[] args)
    {
        string path = "";
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--path" && i + 1 < args.Length)
            {
                path = args[++i];
            }
            else if (!args[i].StartsWith('-'))
            {
                path = args[i];
            }
        }

        object folder = Shell.GetFolderItem(shell, ParsePath(path));
        foreach (var name in Shell.ListFolder(folder))
        {
            Console.WriteLine(name);
        }
        return 0;
    }

    private static int Probe(dynamic shell, string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("probe requires <path>");
            return 2;
        }

        var segments = ParsePath(args[0]);
        var fileName = segments.Length > 0 ? segments[^1] : null;
        var folderSegments = segments.Length > 1 ? segments[..^1] : [];
        object folderItem = Shell.GetFolderItem(shell, folderSegments);
        Console.WriteLine("folder FolderItem type: " + folderItem.GetType().FullName);
        try
        {
            var si = NativeMethods.ComObjectToShellItem(folderItem, "folder");
            Console.WriteLine("folder -> IShellItem OK: " + si.GetType().Name);
        }
        catch (Exception ex)
        {
            Console.WriteLine("folder -> IShellItem FAIL: " + ex.Message);
        }

        if (fileName is not null)
        {
            object? fileItem = Shell.GetFileItem(folderItem, fileName);
            if (fileItem is null)
            {
                Console.WriteLine("file not found: " + fileName);
                return 1;
            }
            Console.WriteLine("file FolderItem type: " + fileItem.GetType().FullName);
            var si = NativeMethods.ComObjectToShellItem(fileItem, "file");
            Console.WriteLine("file -> IShellItem OK: " + si.GetType().Name);
        }
        return 0;
    }

    private static int Delete(dynamic shell, string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("delete requires <path>");
            return 2;
        }

        var path = args[0];
        var recycle = args.Contains("--recycle");
        var segments = ParsePath(path);
        if (segments.Length < 1)
        {
            Console.Error.WriteLine("delete requires a file path, e.g. switch/StardewMAPI-nx/foo.nro");
            return 2;
        }

        object folderItem = Shell.GetFolderItem(shell, segments[..^1]);
        var fileName = segments[^1];
        object? fileItem = Shell.GetFileItem(folderItem, fileName);
        object targetItem;
        if (fileItem is not null)
        {
            targetItem = fileItem;
        }
        else
        {
            try
            {
                targetItem = Shell.GetFolderItem(shell, segments);
            }
            catch (FileNotFoundException)
            {
                Console.Error.WriteLine($"file not found on device: {path}");
                return 1;
            }

            Console.WriteLine($"folder delete is not supported by the device MTP responder; use delete-dir for '{path}'");
            return 1;
        }

        var item = NativeMethods.ComObjectToShellItem(targetItem, path);
        uint flags = SafeFlags | (recycle ? 0x00080000u : 0u);
        var op = NativeMethods.CreateFileOperation(flags);
        NativeMethods.CheckHr(op.DeleteItem(item, IntPtr.Zero), "DeleteItem");
        NativeMethods.CheckHr(op.PerformOperations(), "PerformOperations");
        NativeMethods.CheckHr(op.GetAnyOperationsAborted(out var aborted), "GetAnyOperationsAborted");
        if (aborted)
        {
            Console.Error.WriteLine("delete aborted");
            return 1;
        }

        Console.WriteLine($"deleted: {path}");
        return 0;
    }

    private static int DeleteDir(dynamic shell, string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("delete-dir requires <folder>");
            return 2;
        }

        var path = args[0];
        var segments = ParsePath(path);
        if (segments.Length < 1)
        {
            Console.Error.WriteLine("delete-dir requires a folder path, e.g. switch/StardewMAPI-nx/Content");
            return 2;
        }

        object folderItem;
        try
        {
            folderItem = Shell.GetFolderItem(shell, segments);
        }
        catch (FileNotFoundException)
        {
            Console.Error.WriteLine($"folder not found on device: {path}");
            return 1;
        }

        var files = new List<object>();
        CollectFiles(folderItem, files);
        Console.WriteLine($"delete-dir: {files.Count} file(s) under {path}");
        const int BatchSize = 64;
        int deleted = 0;
        for (int start = 0; start < files.Count; start += BatchSize)
        {
            int end = Math.Min(start + BatchSize, files.Count);
            var shellItems = new List<IShellItem>(end - start);
            var op = NativeMethods.CreateFileOperation(SafeFlags);
            for (int i = start; i < end; i++)
            {
                var item = NativeMethods.ComObjectToShellItem(files[i], path);
                shellItems.Add(item);
                NativeMethods.CheckHr(op.DeleteItem(item, IntPtr.Zero), "DeleteItem");
            }

            try
            {
                NativeMethods.CheckHr(op.PerformOperations(), "PerformOperations");
                NativeMethods.CheckHr(op.GetAnyOperationsAborted(out bool aborted), "GetAnyOperationsAborted");
                if (aborted)
                {
                    Console.Error.WriteLine($"delete-dir aborted after {deleted} of {files.Count} file(s)");
                    return 1;
                }
            }
            finally
            {
                foreach (var shellItem in shellItems)
                {
                    Marshal.ReleaseComObject(shellItem);
                }
            }

            deleted = end;
            if (deleted % (BatchSize * 8) == 0 || deleted == files.Count)
            {
                Console.WriteLine($"delete-dir: {deleted}/{files.Count}");
            }
        }

        Console.WriteLine($"deleted {deleted} file(s) under {path}");
        return 0;
    }

    private static void CollectFiles(object folderItem, List<object> files)
    {
        dynamic folder = ((dynamic)folderItem).GetFolder;
        dynamic items = folder.Items();
        int count = items.Count;
        for (int i = 0; i < count; i++)
        {
            dynamic item = items.Item(i);
            if ((bool)item.IsFolder)
            {
                CollectFiles((object)item, files);
            }
            else
            {
                files.Add((object)item);
            }
        }
    }

    private static int Copy(dynamic shell, string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("copy requires <localFile> <destFolder> [name]");
            return 2;
        }

        var source = Path.GetFullPath(args[0]);
        if (!File.Exists(source))
        {
            Console.Error.WriteLine($"source file not found: {source}");
            return 1;
        }

        var destSegments = ParsePath(args[1]);
        var name = args.Length >= 3 ? args[2] : Path.GetFileName(source);
        object folderItem = Shell.GetFolderItem(shell, destSegments);
        var srcItem = NativeMethods.LocalItemFromPath(source);
        var folderShellItem = NativeMethods.ComObjectToShellItem(folderItem, args[1]);

        var op = NativeMethods.CreateFileOperation(SafeFlags);
        NativeMethods.CheckHr(op.CopyItem(srcItem, folderShellItem, name, IntPtr.Zero), "CopyItem");
        NativeMethods.CheckHr(op.PerformOperations(), "PerformOperations");
        NativeMethods.CheckHr(op.GetAnyOperationsAborted(out var aborted), "GetAnyOperationsAborted");
        if (aborted)
        {
            Console.Error.WriteLine("copy aborted");
            return 1;
        }

        Console.WriteLine($"copied: {source} -> {args[1]}/{name}");
        return 0;
    }

    /// <summary>Copies many local files into one device folder in a single IFileOperation (one PerformOperations for the whole list).</summary>
    private static int CopyList(dynamic shell, string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("copy-list requires <destFolder> <listFile>");
            return 2;
        }

        var listFile = Path.GetFullPath(args[1]);
        if (!File.Exists(listFile))
        {
            Console.Error.WriteLine($"list file not found: {listFile}");
            return 1;
        }

        var paths = File.ReadAllLines(listFile)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToArray();
        if (paths.Length == 0)
        {
            Console.WriteLine("copy-list: nothing to copy");
            return 0;
        }

        foreach (var path in paths)
        {
            if (!File.Exists(path))
            {
                Console.Error.WriteLine($"source file not found: {path}");
                return 1;
            }
        }

        var destSegments = ParsePath(args[0]);
        object folderItem = Shell.GetFolderItem(shell, destSegments);
        var folderShellItem = NativeMethods.ComObjectToShellItem(folderItem, args[0]);

        var pidls = new IntPtr[paths.Length];
        var localItems = new object[paths.Length];
        try
        {
            for (int i = 0; i < paths.Length; i++)
            {
                var item = NativeMethods.LocalItemFromPath(paths[i]);
                localItems[i] = item;
                IntPtr punk = Marshal.GetIUnknownForObject(item);
                try
                {
                    var hr = NativeMethods.SHGetIDListFromObject(punk, out pidls[i]);
                    NativeMethods.CheckHr(hr, "SHGetIDListFromObject");
                }
                finally
                {
                    Marshal.Release(punk);
                }
            }

            var hrArray = NativeMethods.SHCreateShellItemArrayFromIDLists((uint)paths.Length, pidls, out var array);
            NativeMethods.CheckHr(hrArray, "SHCreateShellItemArrayFromIDLists");
            try
            {
                IntPtr punkArray = Marshal.GetIUnknownForObject(array);
                try
                {
                    var op = NativeMethods.CreateFileOperation(SafeFlags);
                    NativeMethods.CheckHr(op.CopyItems(punkArray, folderShellItem), "CopyItems");
                    NativeMethods.CheckHr(op.PerformOperations(), "PerformOperations");
                    NativeMethods.CheckHr(op.GetAnyOperationsAborted(out var aborted), "GetAnyOperationsAborted");
                    if (aborted)
                    {
                        Console.Error.WriteLine("copy-list aborted");
                        return 1;
                    }
                }
                finally
                {
                    Marshal.Release(punkArray);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(array);
            }
        }
        finally
        {
            foreach (var pidl in pidls)
            {
                if (pidl != IntPtr.Zero)
                {
                    NativeMethods.ILFree(pidl);
                }
            }
        }

        Console.WriteLine($"copied {paths.Length} file(s) -> {args[0]}");
        return 0;
    }

    private static int CopyDir(dynamic shell, string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("copy-dir requires <localDir> <destFolder> [name]");
            return 2;
        }

        var source = Path.GetFullPath(args[0]);
        if (!Directory.Exists(source))
        {
            Console.Error.WriteLine($"source directory not found: {source}");
            return 1;
        }

        var destSegments = ParsePath(args[1]);
        var name = args.Length >= 3 ? args[2] : Path.GetFileName(source);
        object folderItem = Shell.GetFolderItem(shell, destSegments);
        var srcItem = NativeMethods.LocalItemFromPath(source);
        var folderShellItem = NativeMethods.ComObjectToShellItem(folderItem, args[1]);

        Console.WriteLine($"copying directory: {source} -> {args[1]}/{name} ...");
        var op = NativeMethods.CreateFileOperation(SafeFlags);
        NativeMethods.CheckHr(op.CopyItem(srcItem, folderShellItem, name, IntPtr.Zero), "CopyItem");
        NativeMethods.CheckHr(op.PerformOperations(), "PerformOperations");
        NativeMethods.CheckHr(op.GetAnyOperationsAborted(out var aborted), "GetAnyOperationsAborted");
        if (aborted)
        {
            Console.Error.WriteLine("copy-dir aborted");
            return 1;
        }

        Console.WriteLine($"copied directory: {source} -> {args[1]}/{name}");
        return 0;
    }

    private static int Rename(dynamic shell, string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("rename requires <path> <newName>");
            return 2;
        }

        var segments = ParsePath(args[0]);
        if (segments.Length < 1)
        {
            Console.Error.WriteLine("rename requires a file path, e.g. switch/StardewMAPI-nx/foo.nro");
            return 2;
        }

        var newName = args[1];
        if (newName.Contains('/') || newName.Contains('\\'))
        {
            Console.Error.WriteLine("rename <newName> must be a plain file name");
            return 2;
        }

        object folderItem = Shell.GetFolderItem(shell, segments[..^1]);
        var fileName = segments[^1];
        object? fileItem = Shell.GetFileItem(folderItem, fileName);
        if (fileItem is null)
        {
            Console.Error.WriteLine($"file not found on device: {args[0]}");
            return 1;
        }

        var item = NativeMethods.ComObjectToShellItem(fileItem, args[0]);
        var op = NativeMethods.CreateFileOperation(SafeFlags);
        NativeMethods.CheckHr(op.RenameItem(item, newName, IntPtr.Zero), "RenameItem");
        NativeMethods.CheckHr(op.PerformOperations(), "PerformOperations");
        NativeMethods.CheckHr(op.GetAnyOperationsAborted(out var aborted), "GetAnyOperationsAborted");
        if (aborted)
        {
            Console.Error.WriteLine("rename aborted");
            return 1;
        }

        Console.WriteLine($"renamed: {args[0]} -> {newName}");
        return 0;
    }

    private static int Move(dynamic shell, string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("move requires <srcPath> <destFolder>");
            return 2;
        }

        var segments = ParsePath(args[0]);
        if (segments.Length < 1)
        {
            Console.Error.WriteLine("move requires a file path, e.g. switch/StardewMAPI-nx/foo.nro");
            return 2;
        }

        object srcFolder = Shell.GetFolderItem(shell, segments[..^1]);
        var fileName = segments[^1];
        object? fileItem = Shell.GetFileItem(srcFolder, fileName);
        if (fileItem is null)
        {
            Console.Error.WriteLine($"file not found on device: {args[0]}");
            return 1;
        }

        var item = NativeMethods.ComObjectToShellItem(fileItem, args[0]);
        object destFolderItem = Shell.GetFolderItem(shell, ParsePath(args[1]));
        var destShellItem = NativeMethods.ComObjectToShellItem(destFolderItem, args[1]);
        var op = NativeMethods.CreateFileOperation(SafeFlags);
        NativeMethods.CheckHr(op.MoveItem(item, destShellItem, fileName, IntPtr.Zero), "MoveItem");
        NativeMethods.CheckHr(op.PerformOperations(), "PerformOperations");
        NativeMethods.CheckHr(op.GetAnyOperationsAborted(out var aborted), "GetAnyOperationsAborted");
        if (aborted)
        {
            Console.Error.WriteLine("move aborted");
            return 1;
        }

        Console.WriteLine($"moved: {args[0]} -> {args[1]}/{fileName}");
        return 0;
    }

    private static int MkDir(dynamic shell, string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("mkdir requires <path>");
            return 2;
        }

        var segments = ParsePath(args[0]);
        if (segments.Length < 1)
        {
            Console.Error.WriteLine("mkdir requires a folder path, e.g. switch/StardewMAPI-nx/foo");
            return 2;
        }

        object folderItem = Shell.GetFolderItem(shell, segments[..^1]);
        var name = segments[^1];
        var folderShellItem = NativeMethods.ComObjectToShellItem(folderItem, string.Join('/', segments[..^1]));
        var op = NativeMethods.CreateFileOperation(SafeFlags);
        NativeMethods.CheckHr(op.NewItem(folderShellItem, 0x10 /* FILE_ATTRIBUTE_DIRECTORY */, name, null!, IntPtr.Zero), "NewItem");
        NativeMethods.CheckHr(op.PerformOperations(), "PerformOperations");
        NativeMethods.CheckHr(op.GetAnyOperationsAborted(out var aborted), "GetAnyOperationsAborted");
        if (aborted)
        {
            Console.Error.WriteLine("mkdir aborted");
            return 1;
        }

        Console.WriteLine($"created folder: {args[0]}");
        return 0;
    }
}
