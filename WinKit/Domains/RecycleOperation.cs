using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using WinKit.Core;

namespace WinKit.Domains;

// Native Shell interfaces: vtable order follows shobjidl_core.h.
[ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IRecycleFileOperation
{
    [PreserveSig] int Advise(nint sink, out uint cookie);
    [PreserveSig] int Unadvise(uint cookie);
    [PreserveSig] int SetOperationFlags(uint flags);
    [PreserveSig] int SetProgressMessage(nint message);
    [PreserveSig] int SetProgressDialog(nint dialog);
    [PreserveSig] int SetProperties(nint properties);
    [PreserveSig] int SetOwnerWindow(nint hwnd);
    [PreserveSig] int ApplyPropertiesToItem(nint item);
    [PreserveSig] int ApplyPropertiesToItems(nint items);
    [PreserveSig] int RenameItem(nint item, nint name, nint sink);
    [PreserveSig] int RenameItems(nint items, nint name);
    [PreserveSig] int MoveItem(nint item, nint destination, nint name, nint sink);
    [PreserveSig] int MoveItems(nint items, nint destination);
    [PreserveSig] int CopyItem(nint item, nint destination, nint name, nint sink);
    [PreserveSig] int CopyItems(nint items, nint destination);
    [PreserveSig] int DeleteItem(nint item, nint sink);
    [PreserveSig] int DeleteItems(nint items);
    [PreserveSig] int NewItem(nint destination, uint attributes, nint name, nint template, nint sink);
    [PreserveSig] int PerformOperations();
    [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
}

[ComVisible(true), Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IRecycleProgressSink
{
    [PreserveSig] int StartOperations();
    [PreserveSig] int FinishOperations(int result);
    [PreserveSig] int PreRenameItem(uint flags, nint item, nint name);
    [PreserveSig] int PostRenameItem(uint flags, nint item, nint name, int result, nint created);
    [PreserveSig] int PreMoveItem(uint flags, nint item, nint destination, nint name);
    [PreserveSig] int PostMoveItem(uint flags, nint item, nint destination, nint name, int result, nint created);
    [PreserveSig] int PreCopyItem(uint flags, nint item, nint destination, nint name);
    [PreserveSig] int PostCopyItem(uint flags, nint item, nint destination, nint name, int result, nint created);
    [PreserveSig] int PreDeleteItem(uint flags, nint item);
    [PreserveSig] int PostDeleteItem(uint flags, nint item, int result, nint created);
    [PreserveSig] int PreNewItem(uint flags, nint destination, nint name);
    [PreserveSig] int PostNewItem(uint flags, nint destination, nint name, nint templateName, uint attributes, int result, nint created);
    [PreserveSig] int UpdateProgress(uint total, uint completed);
    [PreserveSig] int ResetTimer();
    [PreserveSig] int PauseTimer();
    [PreserveSig] int ResumeTimer();
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class RecycleProgressSink : IRecycleProgressSink
{
    private const int EAccessDenied = unchecked((int)0x80070005);
    internal const uint RecycleIfPossible = 0x80;
    internal int Recycled { get; private set; }
    internal bool Failed { get; private set; }
    public int StartOperations() => 0;
    public int FinishOperations(int result) { Failed |= result < 0; return 0; }
    public int PreRenameItem(uint flags, nint item, nint name) => EAccessDenied;
    public int PostRenameItem(uint flags, nint item, nint name, int result, nint created) => 0;
    public int PreMoveItem(uint flags, nint item, nint destination, nint name) => EAccessDenied;
    public int PostMoveItem(uint flags, nint item, nint destination, nint name, int result, nint created) => 0;
    public int PreCopyItem(uint flags, nint item, nint destination, nint name) => EAccessDenied;
    public int PostCopyItem(uint flags, nint item, nint destination, nint name, int result, nint created) => 0;
    public int PreDeleteItem(uint flags, nint item)
    {
        if ((flags & RecycleIfPossible) != 0) return 0;
        Failed = true;
        return EAccessDenied;
    }
    public int PostDeleteItem(uint flags, nint item, int result, nint created)
    {
        // Microsoft documents newly-created IShellItem as null for a fully deleted item.
        if (result < 0 || created == 0) { Failed = true; return EAccessDenied; }
        Recycled++;
        return 0;
    }
    public int PreNewItem(uint flags, nint destination, nint name) => EAccessDenied;
    public int PostNewItem(uint flags, nint destination, nint name, nint templateName, uint attributes, int result, nint created) => 0;
    public int UpdateProgress(uint total, uint completed) => 0;
    public int ResetTimer() => 0;
    public int PauseTimer() => 0;
    public int ResumeTimer() => 0;
}

internal static class RecycleOperation
{
    private static readonly Guid ClassId = new("3AD05575-8857-4850-9277-11B85BDB8E09");
    private static readonly Guid OperationId = new("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8");
    private static readonly Guid ItemId = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");
    // Explicit recycle (not delete permanently), stop on errors, no error UI.
    // Retain nuke warning and do not suppress confirmation of permanent deletion.
    private const uint Flags = 0x00080000 | 0x00100000 | 0x0400 | 0x0004 | 0x4000 | 0x0040;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, nint bindContext, in Guid iid, out nint item);

    private static void Check(int result, string operation)
    {
        if (result < 0) throw new WinException(WinUtil.Win32FromHResult(operation, result));
    }

    internal static JsonNode Trash(IReadOnlyList<string> paths)
        => ComHelper.RunOnSta<JsonNode>(() =>
        {
            object? instance = null;
            nint sinkPointer = 0;
            var items = new List<nint>();
            var sink = new RecycleProgressSink();
            try
            {
                Check(ComHelper.CoCreateInstance(in ClassId, 0, ComHelper.CLSCTX_ALL, in OperationId, out instance), "CoCreateInstance(FileOperation)");
                if (instance is not IRecycleFileOperation op) throw WinException.Unsupported("IFileOperation unavailable");
                Check(op.SetOperationFlags(Flags), "IFileOperation::SetOperationFlags");
                sinkPointer = Marshal.GetComInterfaceForObject(sink, typeof(IRecycleProgressSink));
                foreach (string path in paths)
                {
                    Check(SHCreateItemFromParsingName(path, 0, in ItemId, out nint item), "SHCreateItemFromParsingName");
                    if (item == 0) throw WinException.Io("Shell item was not created");
                    items.Add(item);
                    Check(op.DeleteItem(item, sinkPointer), "IFileOperation::DeleteItem");
                }
                Check(op.PerformOperations(), "IFileOperation::PerformOperations");
                Check(op.GetAnyOperationsAborted(out bool aborted), "IFileOperation::GetAnyOperationsAborted");
                if (aborted || sink.Failed || sink.Recycled != paths.Count)
                    throw WinException.Io("Recycle Bin did not confirm all requested items; check partial results");
                var result = new JsonArray();
                foreach (var path in paths) result.Add(path);
                return new JsonObject { ["trashed"] = result, ["count"] = result.Count, ["recoverable"] = true };
            }
            finally
            {
                // Release operation while sink/items remain alive, then release our references.
                ComHelper.SafeRelease(instance);
                foreach (nint item in items) Marshal.Release(item);
                if (sinkPointer != 0) Marshal.Release(sinkPointer);
                GC.KeepAlive(sink);
            }
        });
}
