using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Otear.Interop;

namespace Otear.Services;

/// <summary>
/// Keeps the keyboard focus inside the window's XAML content. WinUI only hands the Win32 focus to its content
/// (the XAML island) when the window is activated. When another program sets the focus to the window itself
/// while it is already active, the keys go to the bare top-level window and XAML never sees them: the window
/// looks active but every shortcut is dead until a click. The NVIDIA overlay does exactly this when it shows
/// a notification (e.g. after an Alt+F1 screenshot). This watches for the top-level window receiving the
/// focus (WM_SETFOCUS, via a comctl32 window subclass) and gives it back to the content.
/// </summary>
internal sealed unsafe class IslandFocusKeeper : IDisposable
{
    private const nuint SubclassId = 2; // 1 is WindowSizing
    private readonly nint _hwnd;
    private readonly DispatcherQueue _dispatcher;
    private readonly Func<XamlRoot?> _xamlRoot;
    private GCHandle _self;
    private bool _installed, _pending;

    public IslandFocusKeeper(nint hwnd, DispatcherQueue dispatcher, Func<XamlRoot?> xamlRoot)
    {
        _hwnd = hwnd;
        _dispatcher = dispatcher;
        _xamlRoot = xamlRoot;
        _self = GCHandle.Alloc(this);
        _installed = Win32.SetWindowSubclass(hwnd, &SubclassProc, SubclassId, (nuint)GCHandle.ToIntPtr(_self));
        if (!_installed) Log.Warn("SetWindowSubclass failed; keyboard focus will not be restored to the content");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint SubclassProc(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint refData)
    {
        nint result = Win32.DefSubclassProc(hwnd, msg, wParam, lParam);
        if (msg == Win32.WM_SETFOCUS && refData != 0)
        {
            try
            {
                if (GCHandle.FromIntPtr((nint)refData).Target is IslandFocusKeeper self) self.Schedule();
            }
            catch
            {
                // Never let an exception cross the native boundary.
            }
        }
        return result;
    }

    /// <summary>
    /// Checked after the current message: during an activation WinUI moves the focus on to its content by
    /// itself, and whoever set the focus may still be busy moving it around.
    /// </summary>
    private void Schedule()
    {
        if (_pending) return;
        _pending = true;
        if (!_dispatcher.TryEnqueue(Restore)) _pending = false;
    }

    private void Restore()
    {
        _pending = false;
        if (!_installed || Win32.GetFocus() != _hwnd) return;
        try
        {
            if (_xamlRoot()?.ContentIsland is not { } island) return;
            var focus = InputFocusController.GetForIsland(island);
            if (focus is null || focus.HasFocus) return;
            bool ok = focus.TrySetFocus();
            Log.Info(ok ? "keyboard focus was on the bare window; returned it to the content"
                        : "keyboard focus was on the bare window; could not return it to the content");
        }
        catch (Exception ex)
        {
            Log.Warn($"restoring keyboard focus failed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_installed) Win32.RemoveWindowSubclass(_hwnd, &SubclassProc, SubclassId);
        _installed = false;
        if (_self.IsAllocated) _self.Free();
    }
}
