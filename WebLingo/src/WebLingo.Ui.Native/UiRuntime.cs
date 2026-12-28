#if NATIVE_CSHARP
using System.Collections.Generic;
using System.Threading;
using Native.UI.Multiplatform.Controls;
using Native.UI.Multiplatform.Design;
using UiApp = Native.UI.Multiplatform.Application;
using UiComponent = Native.UI.Multiplatform.Component;
using UiControl = Native.UI.Multiplatform.Control;
using UiForm = Native.UI.Multiplatform.Form;
using UiTimer = Native.UI.Multiplatform.Timer;

namespace WebLingo.Ui.Native;

internal sealed class UiEventPayload
{
    public string EventName { get; }
    public string TargetName { get; }
    public string TargetType { get; }
    public string? Text { get; }
    public int? IntValue { get; }
    public bool? BoolValue { get; }
    public int? SelectedIndex { get; }

    public UiEventPayload(string eventName, string targetName, string targetType, string? text = null,
        int? intValue = null, bool? boolValue = null, int? selectedIndex = null)
    {
        EventName = eventName;
        TargetName = targetName;
        TargetType = targetType;
        Text = text;
        IntValue = intValue;
        BoolValue = boolValue;
        SelectedIndex = selectedIndex;
    }

    public static UiEventPayload FromControl(string eventName, UiControl control)
    {
        int? intValue = null;
        bool? boolValue = null;
        int? selectedIndex = null;
        if (control is CheckBox chk) boolValue = chk.Checked;
        else if (control is RadioButton rad) boolValue = rad.Checked;
        else if (control is ListBox lb) selectedIndex = lb.SelectedIndex;
        else if (control is ComboBox cb) selectedIndex = cb.SelectedIndex;
        else if (control is ProgressBar pb) intValue = pb.Value;
        else if (control is NumericUpDown nud) intValue = nud.Value;
        else if (control is TrackBar tb) intValue = tb.Value;
        return new UiEventPayload(eventName, control.Name ?? "", ControlPropertyInspector.GetControlTypeName(control),
            control.Text ?? "", intValue, boolValue, selectedIndex);
    }
}

internal sealed class UiSubscription
{
    private readonly object _gate = new();
    private readonly Queue<UiEventPayload> _pending = new();
    private System.Action<UiEventPayload?>? _waiter;
    private System.Action? _unhook;
    private bool _closed;

    public int Id { get; }
    public string EventName { get; }

    public UiSubscription(int id, string eventName)
    {
        Id = id;
        EventName = eventName;
    }

    public void SetUnhook(System.Action unhook)
    {
        lock (_gate)
        {
            if (_closed) { unhook(); return; }
            _unhook = unhook;
        }
    }

    public void Enqueue(UiEventPayload payload)
    {
        System.Action<UiEventPayload?>? waiter = null;
        lock (_gate)
        {
            if (_closed) return;
            if (_waiter is not null)
            {
                waiter = _waiter;
                _waiter = null;
            }
            else
            {
                _pending.Enqueue(payload);
            }
        }
        waiter?.Invoke(payload);
    }

    public void Next(System.Action<UiEventPayload?> onReady)
    {
        UiEventPayload? immediate = null;
        var hasImmediate = false;
        var closed = false;
        lock (_gate)
        {
            if (_pending.Count > 0)
            {
                immediate = _pending.Dequeue();
                hasImmediate = true;
            }
            else if (_closed)
            {
                closed = true;
            }
            else
            {
                _waiter = onReady;
            }
        }
        if (hasImmediate) onReady(immediate);
        else if (closed) onReady(null);
    }

    public void Close()
    {
        System.Action<UiEventPayload?>? waiter;
        System.Action? unhook;
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
            _pending.Clear();
            waiter = _waiter;
            _waiter = null;
            unhook = _unhook;
            _unhook = null;
        }
        try { unhook?.Invoke(); } catch { }
        waiter?.Invoke(null);
    }
}

internal sealed class UiHostHandle : IDisposable
{
    private readonly List<UiSubscription> _subscriptions = new();
    private readonly List<UiHostHandle> _attachedChildren = new();
    public UiComponent? Target { get; private set; }
    public bool OwnsTarget { get; set; }

    public UiHostHandle(UiComponent target, bool ownsTarget)
    {
        Target = target;
        OwnsTarget = ownsTarget;
    }

    public bool IsAlive => Target is not null && !Target.IsDisposing;

    public void AddSubscription(UiSubscription sub)
    {
        lock (_subscriptions) { _subscriptions.Add(sub); }
        UiSession.RegisterSubscription(sub);
    }

    public void Unsubscribe(string? eventName)
    {
        List<UiSubscription> toClose = new();
        lock (_subscriptions)
        {
            for (var i = _subscriptions.Count - 1; i >= 0; i--)
            {
                var sub = _subscriptions[i];
                if (eventName is null || string.Equals(sub.EventName, eventName, StringComparison.OrdinalIgnoreCase))
                {
                    toClose.Add(sub);
                    _subscriptions.RemoveAt(i);
                }
            }
        }
        foreach (var sub in toClose)
        {
            UiSession.UnregisterSubscription(sub.Id);
            sub.Close();
        }
    }

    public void AttachChild(UiHostHandle child)
    {
        if (!child.OwnsTarget) return;
        child.OwnsTarget = false;
        lock (_attachedChildren) { _attachedChildren.Add(child); }
    }

    public void DetachChild(UiHostHandle child)
    {
        var removed = false;
        lock (_attachedChildren) { removed = _attachedChildren.Remove(child); }
        if (removed && child.Target is { Owner: null }) child.OwnsTarget = true;
    }

    public void MarkConsumedByRun()
    {
        OwnsTarget = false;
    }

    public void ClearAfterRun()
    {
        Unsubscribe(null);
        FreeAttachedChildren();
        Target = null;
        OwnsTarget = false;
    }

    private void FreeAttachedChildren()
    {
        List<UiHostHandle> children;
        lock (_attachedChildren)
        {
            if (_attachedChildren.Count == 0) return;
            children = new List<UiHostHandle>(_attachedChildren.Count);
            for (var i = 0; i < _attachedChildren.Count; i++) children.Add(_attachedChildren[i]);
            _attachedChildren.Clear();
        }
        for (var i = children.Count - 1; i >= 0; i--)
        {
            var child = children[i];
            child.Unsubscribe(null);
            child.FreeAttachedChildren();
            var target = child.Target;
            child.Target = null;
            child.OwnsTarget = false;
            if (target is not null && !target.IsDisposing && target.Owner is null)
            {
                UiSession.RunOnUiThread(() =>
                {
                    if (!target.IsDisposing) Object.Free(target);
                });
            }
        }
    }

    public void Dispose()
    {
        Unsubscribe(null);
        var target = Target;
        Target = null;
        var owns = OwnsTarget;
        OwnsTarget = false;
        if (owns && target is not null && !target.IsDisposing)
        {
            UiSession.RunOnUiThread(() =>
            {
                if (!target.IsDisposing) Object.Free(target);
            });
        }
        FreeAttachedChildren();
    }
}

internal static class UiSession
{
    private static readonly object Gate = new();
    private static readonly Dictionary<int, UiSubscription> Subscriptions = new();
    private static int _nextSubId;
    private static volatile bool _loopRunning;
    private static UiHostHandle? _runningFormHandle;

    public static bool IsLoopRunning => _loopRunning;

    public static int AllocateSubscriptionId() => Interlocked.Increment(ref _nextSubId);

    public static void RegisterSubscription(UiSubscription sub)
    {
        lock (Gate) { Subscriptions[sub.Id] = sub; }
    }

    public static void UnregisterSubscription(int id)
    {
        lock (Gate) { Subscriptions.Remove(id); }
    }

    public static UiSubscription? FindSubscription(int id)
    {
        lock (Gate) { return Subscriptions.TryGetValue(id, out var sub) ? sub : null; }
    }

    public static void CloseAllSubscriptions()
    {
        List<UiSubscription> all;
        lock (Gate)
        {
            all = new List<UiSubscription>(Subscriptions.Count);
            foreach (var pair in Subscriptions) all.Add(pair.Value);
            Subscriptions.Clear();
        }
        foreach (var sub in all) sub.Close();
    }

    public static T RunOnUiThread<T>(Func<T> action)
    {
        if (_loopRunning && UiApp.InvokeRequired)
        {
            T result = default!;
            Exception? captured = null;
            UiApp.Invoke(() =>
            {
                try { result = action(); }
                catch (Exception ex) { captured = ex; }
            });
            if (captured is not null) throw captured;
            return result;
        }
        return action();
    }

    public static void RunOnUiThread(System.Action action)
    {
        if (_loopRunning && UiApp.InvokeRequired)
        {
            Exception? captured = null;
            UiApp.Invoke(() =>
            {
                try { action(); }
                catch (Exception ex) { captured = ex; }
            });
            if (captured is not null) throw captured;
            return;
        }
        action();
    }

    public static bool TryStartRun(UiHostHandle formHandle, UiForm form, System.Action onFinished, out string? error)
    {
        error = null;
        lock (Gate)
        {
            if (_loopRunning)
            {
                error = "A ui:native application loop is already running.";
                return false;
            }
            _loopRunning = true;
            _runningFormHandle = formHandle;
        }
        formHandle.MarkConsumedByRun();
        var uiThread = new Thread(() =>
        {
            try
            {
                UiApp.Run(form);
            }
            finally
            {
                lock (Gate)
                {
                    _loopRunning = false;
                    _runningFormHandle = null;
                }
                formHandle.ClearAfterRun();
                CloseAllSubscriptions();
                onFinished();
            }
        })
        {
            Name = "WebLingo UI",
            IsBackground = false
        };
        if (OperatingSystem.IsWindows()) uiThread.SetApartmentState(ApartmentState.STA);
        uiThread.Start();
        return true;
    }

    public static void RequestExit()
    {
        if (_loopRunning)
        {
            if (UiApp.InvokeRequired) UiApp.BeginInvoke(() => UiApp.Exit());
            else UiApp.Exit();
        }
        else
        {
            CloseAllSubscriptions();
        }
    }
}
#endif
