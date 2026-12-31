#if NATIVE_CSHARP
using System.Collections.Generic;
using System.Threading;
using Native.UI.Multiplatform.Controls;
using Native.UI.Multiplatform.Design;
using UiApp = Native.UI.Multiplatform.Application;
using UiComponent = Native.UI.Multiplatform.Component;
using UiContainer = Native.UI.Multiplatform.ContainerControl;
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
        if (Target is { } target) UiSession.RegisterSubscription(target, sub);
        else UiSession.RegisterSubscription(null, sub);
    }

    public void Unsubscribe(string? eventName)
    {
        if (Target is { } target) UiSession.CloseSubscriptionsFor(target, eventName);
    }

    public void AttachChild(UiHostHandle child)
    {
        if (!child.OwnsTarget || Target is null || child.Target is null) return;
        child.OwnsTarget = false;
        UiSession.AttachChild(Target, child.Target);
    }

    public void DetachChild(UiHostHandle child)
    {
        if (Target is null || child.Target is null) return;
        if (UiSession.DetachChild(Target, child.Target) && child.Target.Owner is null)
            child.OwnsTarget = true;
    }

    public void MarkConsumedByRun()
    {
        OwnsTarget = false;
    }

    public void ClearAfterRun()
    {
        Target = null;
        OwnsTarget = false;
    }

    public void Dispose()
    {
        var target = Target;
        Target = null;
        var owns = OwnsTarget;
        OwnsTarget = false;
        // Only owning handles tear down the underlying native Component and its attached subtree/subscriptions.
        // Non-owning wrapper handles (e.g. from form.find(), split.panel1, tabs.addTab()) are lightweight views
        // whose GC collection must never destroy live controls or active event listeners.
        if (owns && target is not null)
        {
            var attached = UiSession.CollectAttachedSubtree(target);
            UiSession.CloseSubscriptionsForSubtree(target, attached);
            UiSession.RunOnUiThread(() =>
            {
                if (!target.IsDisposing) Object.Free(target);
                for (var i = attached.Count - 1; i >= 0; i--)
                {
                    var child = attached[i];
                    if (!child.IsDisposing && child.Owner is null) Object.Free(child);
                }
            });
        }
    }
}

internal static class UiSession
{
    private static readonly object Gate = new();
    private static readonly Dictionary<int, UiSubscription> Subscriptions = new();
    private static readonly Dictionary<UiComponent, List<UiSubscription>> SubscriptionsByTarget = new();
    private static readonly Dictionary<UiComponent, List<UiComponent>> AttachedByParent = new();
    private static int _nextSubId;
    private static volatile bool _loopRunning;
    private static UiHostHandle? _runningFormHandle;

    public static bool IsLoopRunning => _loopRunning;

    public static int AllocateSubscriptionId() => Interlocked.Increment(ref _nextSubId);

    public static void RegisterSubscription(UiComponent? target, UiSubscription sub)
    {
        lock (Gate)
        {
            Subscriptions[sub.Id] = sub;
            if (target is not null)
            {
                if (!SubscriptionsByTarget.TryGetValue(target, out var list))
                {
                    list = new List<UiSubscription>();
                    SubscriptionsByTarget[target] = list;
                }
                list.Add(sub);
            }
        }
    }

    public static void UnregisterSubscription(int id)
    {
        lock (Gate) { Subscriptions.Remove(id); }
    }

    public static UiSubscription? FindSubscription(int id)
    {
        lock (Gate) { return Subscriptions.TryGetValue(id, out var sub) ? sub : null; }
    }

    public static void CloseSubscriptionsFor(UiComponent target, string? eventName)
    {
        List<UiSubscription>? toClose = null;
        lock (Gate)
        {
            if (SubscriptionsByTarget.TryGetValue(target, out var list))
            {
                for (var i = list.Count - 1; i >= 0; i--)
                {
                    var sub = list[i];
                    if (eventName is null || string.Equals(sub.EventName, eventName, StringComparison.OrdinalIgnoreCase))
                    {
                        toClose ??= new List<UiSubscription>();
                        toClose.Add(sub);
                        list.RemoveAt(i);
                        Subscriptions.Remove(sub.Id);
                    }
                }
                if (list.Count == 0) SubscriptionsByTarget.Remove(target);
            }
        }
        if (toClose is not null)
        {
            for (var i = 0; i < toClose.Count; i++) toClose[i].Close();
        }
    }

    public static void CloseSubscriptionsForSubtree(UiComponent root, List<UiComponent> attached)
    {
        CloseSubscriptionsFor(root, null);
        for (var i = 0; i < attached.Count; i++) CloseSubscriptionsFor(attached[i], null);
    }

    public static void AttachChild(UiComponent parent, UiComponent child)
    {
        lock (Gate)
        {
            if (!AttachedByParent.TryGetValue(parent, out var list))
            {
                list = new List<UiComponent>();
                AttachedByParent[parent] = list;
            }
            if (!list.Contains(child)) list.Add(child);
        }
    }

    public static bool DetachChild(UiComponent parent, UiComponent child)
    {
        lock (Gate)
        {
            if (!AttachedByParent.TryGetValue(parent, out var list)) return false;
            var removed = list.Remove(child);
            if (list.Count == 0) AttachedByParent.Remove(parent);
            return removed;
        }
    }

    public static List<UiComponent> CollectAttachedSubtree(UiComponent root)
    {
        var result = new List<UiComponent>();
        var queue = new Queue<UiComponent>();
        var visited = new HashSet<UiComponent>();
        queue.Enqueue(root);
        visited.Add(root);
        lock (Gate)
        {
            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                if (AttachedByParent.TryGetValue(cur, out var attached))
                {
                    for (var i = 0; i < attached.Count; i++)
                    {
                        var ch = attached[i];
                        if (visited.Add(ch))
                        {
                            result.Add(ch);
                            queue.Enqueue(ch);
                        }
                    }
                    AttachedByParent.Remove(cur);
                }
                if (!cur.IsDisposing)
                {
                    for (var i = 0; i < cur.OwnedCount; i++)
                    {
                        var owned = cur.GetOwned(i);
                        if (visited.Add(owned)) queue.Enqueue(owned);
                    }
                    if (cur is UiContainer cc)
                    {
                        for (var i = 0; i < cc.ControlCount; i++)
                        {
                            var childCtrl = cc.GetControl(i);
                            if (visited.Add(childCtrl)) queue.Enqueue(childCtrl);
                        }
                    }
                }
            }
        }
        return result;
    }

    public static void FreeAttachedSubtree(UiComponent root)
    {
        var attached = CollectAttachedSubtree(root);
        CloseSubscriptionsForSubtree(root, attached);
        if (attached.Count == 0) return;
        RunOnUiThread(() =>
        {
            for (var i = attached.Count - 1; i >= 0; i--)
            {
                var child = attached[i];
                if (!child.IsDisposing && child.Owner is null) Object.Free(child);
            }
        });
    }

    public static void CloseAllSubscriptions()
    {
        List<UiSubscription> all;
        lock (Gate)
        {
            all = new List<UiSubscription>(Subscriptions.Count);
            foreach (var pair in Subscriptions) all.Add(pair.Value);
            Subscriptions.Clear();
            SubscriptionsByTarget.Clear();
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
        List<UiComponent>? attachedToFree = null;
        form.Closed += _ =>
        {
            attachedToFree = CollectAttachedSubtree(form);
            WebLingoUiModule.RemoveFormMetadata(form);
        };
        System.Action runBody = () =>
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
                if (attachedToFree is not null)
                {
                    for (var i = attachedToFree.Count - 1; i >= 0; i--)
                    {
                        var child = attachedToFree[i];
                        if (!child.IsDisposing && child.Owner is null) Object.Free(child);
                    }
                }
                onFinished();
            }
        };
        if (OperatingSystem.IsMacOS())
        {
            if (WebLingo.Runtime.WebLingoMainThreadLoop.TryPost(runBody)) return true;
        }
        var uiThread = new Thread(() => runBody())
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
