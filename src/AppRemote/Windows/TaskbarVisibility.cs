using System.Runtime.InteropServices;

namespace AppRemote.Windows;

internal sealed class TaskbarVisibility
{
    private WindowEntry? _hidden;

    public bool IsHidden(WindowEntry entry)
        => _hidden?.Handle == entry.Handle && _hidden.ProcessId == entry.ProcessId;

    public void Apply(WindowEntry? target, bool reapply = false)
    {
        if (_hidden is not null && target?.Handle == _hidden.Handle &&
            target.ProcessId == _hidden.ProcessId && NativeWindows.IsSameWindow(_hidden))
        {
            if (reapply) Change(target.Handle, hide: true);
            return;
        }

        if (_hidden is { } previous)
        {
            if (NativeWindows.IsSameWindow(previous)) Change(previous.Handle, hide: false);
            _hidden = null;
        }

        if (target is null) return;
        if (!NativeWindows.IsSameWindow(target)) return;

        Change(target.Handle, hide: true);
        _hidden = target;
    }

    private static void Change(nint hwnd, bool hide)
    {
        var type = Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11D0-958A-006097C9A090"), throwOnError: true)!;
        var instance = Activator.CreateInstance(type)!;
        try
        {
            var taskbar = (ITaskbarList)instance;
            taskbar.HrInit();
            if (hide) taskbar.DeleteTab(hwnd);
            if (!hide) taskbar.AddTab(hwnd);
        }
        finally
        {
            Marshal.ReleaseComObject(instance);
        }
    }

    [ComImport]
    [Guid("56FDF342-FD6D-11D0-958A-006097C9A090")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList
    {
        void HrInit();
        void AddTab(nint hwnd);
        void DeleteTab(nint hwnd);
        void ActivateTab(nint hwnd);
        void SetActiveAlt(nint hwnd);
    }
}
