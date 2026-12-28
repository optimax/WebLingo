#if NATIVE_CSHARP
using System.Collections.Generic;
using Native.UI.Multiplatform;
using Native.UI.Multiplatform.Controls;
using Native.UI.Multiplatform.Data;
using Native.UI.Multiplatform.Design;
using Native.UI.Multiplatform.Drawing;
using WebLingo.Core;
using WebLingo.Runtime;
using UiApp = Native.UI.Multiplatform.Application;
using UiColor = Native.UI.Multiplatform.Drawing.Color;
using UiComponent = Native.UI.Multiplatform.Component;
using UiControl = Native.UI.Multiplatform.Control;
using UiForm = Native.UI.Multiplatform.Form;

namespace WebLingo.Ui.Native;

internal readonly struct NuiformBindDecl(string controlName, string propertyName, string path, string mode)
{
    public string ControlName { get; } = controlName;
    public string PropertyName { get; } = propertyName;
    public string Path { get; } = path;
    public string Mode { get; } = mode;
}

internal readonly struct NuiformEventDecl(string controlName, string eventName, string handlerName)
{
    public string ControlName { get; } = controlName;
    public string EventName { get; } = eventName;
    public string HandlerName { get; } = handlerName;
}

internal sealed class NuiformMetadata
{
    public List<NuiformBindDecl> Bindings { get; } = new();
    public List<NuiformEventDecl> Events { get; } = new();

    public static NuiformMetadata Collect(NuiformNode root)
    {
        var meta = new NuiformMetadata();
        Walk(root, isRoot: true, meta);
        return meta;
    }

    private static void Walk(NuiformNode node, bool isRoot, NuiformMetadata meta)
    {
        var ctrlName = isRoot ? "" : node.GetAttributeValue("Name", "");
        for (var i = 0; i < node.AttributeCount; i++)
        {
            var attr = node.GetAttribute(i);
            if (string.IsNullOrEmpty(attr.Name) || string.IsNullOrEmpty(attr.Value)) continue;
            if (attr.Name.StartsWith("On", StringComparison.OrdinalIgnoreCase) && attr.Name.Length > 2)
            {
                var ev = NormalizeEventName(attr.Name.Substring(2));
                if (ev is not null) meta.Events.Add(new NuiformEventDecl(ctrlName, ev, attr.Value.Trim()));
                continue;
            }
            var trimmed = attr.Value.Trim();
            if (trimmed.StartsWith("{Bind ", StringComparison.OrdinalIgnoreCase) && trimmed.EndsWith("}", StringComparison.Ordinal))
            {
                var inner = trimmed.Substring(6, trimmed.Length - 7).Trim();
                var path = inner;
                var mode = "twoWay";
                var comma = inner.IndexOf(',');
                if (comma >= 0)
                {
                    path = inner.Substring(0, comma).Trim();
                    var rest = inner.Substring(comma + 1);
                    var eq = rest.IndexOf('=');
                    if (eq >= 0) mode = rest.Substring(eq + 1).Trim();
                }
                if (path.Length > 0 && ctrlName.Length > 0)
                    meta.Bindings.Add(new NuiformBindDecl(ctrlName, attr.Name, path, mode));
            }
        }
        for (var i = 0; i < node.ChildCount; i++)
        {
            var ch = node.GetChild(i);
            if (string.Equals(ch.TagName, "Resources", StringComparison.OrdinalIgnoreCase)) continue;
            Walk(ch, isRoot: false, meta);
        }
    }

    private static string? NormalizeEventName(string suffix) => suffix.ToLowerInvariant() switch
    {
        "click" => "click",
        "doubleclick" => "doubleClick",
        "textchanged" => "textChanged",
        "checkedchanged" => "checkedChanged",
        "selectedindexchanged" or "selectionchanged" => "selectionChanged",
        "valuechanged" => "valueChanged",
        "change" => "change",
        "shown" => "shown",
        "closing" => "closing",
        "closed" => "closed",
        "gotfocus" => "gotFocus",
        "lostfocus" => "lostFocus",
        _ => null
    };
}

public sealed partial class WebLingoUiModule
{
    private static readonly object MetaGate = new();
    private static readonly Dictionary<UiForm, NuiformMetadata> FormMetadata = new();
    private WebLingoNativeClass _observableClass = null!;

    private static readonly string[] BuiltInThemeNames =
    [
        "light", "dark", "fluentLight", "fluentDark", "classic", "obsidian",
        "highContrast", "macLight", "macDark", "adwaitaLight", "adwaitaDark",
        "platformLight", "platformDark"
    ];

    private void RegisterThemesAndMvvm(IWebLingoNativeRegistry registry)
    {
        _observableClass = registry.Class("Observable").DeclareMadeByModule();
        _observableClass
            .DeclareConstructor(1, 1, ConstructObservable)
            .DeclareProperty("value", ObservableGetValue, ObservableSetValue)
            .DeclareMethod("setSilent", 1, ObservableSetSilent)
            .DeclareMethod("notifyChanged", 0, ObservableNotifyChanged)
            .DeclareMethod("dispose", 0, ControlDispose)
            .DeclareMethod("__subscribeChange", 1, ObservableSubscribeChange)
            .DeclareMethod("__unsubscribeChange", 0, ObservableUnsubscribeChange)
            .DeclareMethod("__nextChange", 1, ControlNextEvent)
            .DeclareWebLingoMethods(WebLingoSources.Observable);
        _allHandles.Add(_observableClass);

        _formClass
            .DeclareMethod("bindModel", 1, FormBindModel)
            .DeclareMethod("__eventBindings", 0, FormGetEventBindings)
            .DeclareWebLingoMethods(WebLingoSources.Form);

        registry.Function("themes", 0, GetThemes);
        registry.Function("setTheme", 1, SetGlobalTheme);
        registry.Function("resetTheme", 0, ResetGlobalTheme);
        registry.Function("bind", 4, 1, BindControlToObservable);
    }

    private static void RecordFormMetadata(UiForm form, NuiformMetadata meta)
    {
        lock (MetaGate) { FormMetadata[form] = meta; }
    }

    internal static void RemoveFormMetadata(UiForm form)
    {
        lock (MetaGate) { FormMetadata.Remove(form); }
    }

    private static NuiformMetadata? GetFormMetadata(UiForm form)
    {
        lock (MetaGate) { return FormMetadata.TryGetValue(form, out var m) ? m : null; }
    }

    private bool TryWrapNonVisualPart5(UiComponent comp, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        error = null;
        if (comp is ObservableString or ObservableInt or ObservableBool or ObservableFloat)
            return TryWrapComponent(_observableClass, comp, owns: false, heap, out result, out error);
        return false;
    }

    // Themes
    private static bool TryResolvePalette(WebLingoValue arg, WebLingoHeap heap, out ThemePalette palette, out WebLingoRuntimeError? error)
    {
        palette = ThemePalette.PlatformLight;
        error = null;
        if (arg.Kind == WebLingoValueKind.String)
        {
            var name = heap.GetString(arg).ToLowerInvariant();
            switch (name)
            {
                case "light": palette = ThemePalette.Light; return true;
                case "dark": palette = ThemePalette.Dark; return true;
                case "fluentlight": palette = ThemePalette.FluentLight; return true;
                case "fluentdark": palette = ThemePalette.FluentDark; return true;
                case "classic": palette = ThemePalette.Classic; return true;
                case "obsidian": palette = ThemePalette.Obsidian; return true;
                case "highcontrast": palette = ThemePalette.HighContrast; return true;
                case "maclight": palette = ThemePalette.MacLight; return true;
                case "macdark": palette = ThemePalette.MacDark; return true;
                case "adwaitalight": palette = ThemePalette.AdwaitaLight; return true;
                case "adwaitadark": palette = ThemePalette.AdwaitaDark; return true;
                case "platformlight": palette = ThemePalette.PlatformLight; return true;
                case "platformdark": palette = ThemePalette.PlatformDark; return true;
                default:
                    error = Invalid($"Unknown theme '{name}'.");
                    return false;
            }
        }
        if (arg.Kind == WebLingoValueKind.Map)
        {
            var isDark = ReadOptBool(arg, "isDark", heap, false);
            var baseName = ReadOptString(arg, "base", heap, isDark ? "dark" : "light");
            palette = string.Equals(baseName, "dark", StringComparison.OrdinalIgnoreCase) ? ThemePalette.Dark : ThemePalette.Light;
            var count = heap.MapCount(arg);
            for (var i = 0; i < count; i++)
            {
                var (k, v) = heap.MapEntryAt(arg, i);
                if (k.Kind != WebLingoValueKind.String) continue;
                var key = heap.GetString(k).ToLowerInvariant();
                if (key == "name" && v.Kind == WebLingoValueKind.String) palette.Name = heap.GetString(v);
                else if (key == "isdark" && v.Kind == WebLingoValueKind.Boolean) palette.IsDark = v.AsBoolean;
                else if (key == "cornerradius" && TryAsFloat(v, out var cr)) palette.CornerRadius = cr;
                else if (key == "basefontfamily" && v.Kind == WebLingoValueKind.String) palette.BaseFontFamily = heap.GetString(v);
                else if (key == "basefontsize" && TryAsFloat(v, out var fs)) palette.BaseFontSize = fs;
                else if (v.Kind == WebLingoValueKind.String && UiColor.TryParse(heap.GetString(v), out var col))
                {
                    switch (key)
                    {
                        case "windowback": palette.WindowBack = col; break;
                        case "surface": palette.Surface = col; break;
                        case "surfacealt": palette.SurfaceAlt = col; break;
                        case "border": palette.Border = col; break;
                        case "buttonback": palette.ButtonBack = col; break;
                        case "buttonborder": palette.ButtonBorder = col; break;
                        case "buttonhover": palette.ButtonHover = col; break;
                        case "hover": palette.Hover = col; break;
                        case "band": palette.Band = col; break;
                        case "accent": palette.Accent = col; break;
                        case "accenthover": palette.AccentHover = col; break;
                        case "accentpressed": palette.AccentPressed = col; break;
                        case "accenttext": palette.AccentText = col; break;
                        case "textprimary": palette.TextPrimary = col; break;
                        case "textsecondary": palette.TextSecondary = col; break;
                        case "textdisabled": palette.TextDisabled = col; break;
                        case "success": palette.Success = col; break;
                        case "warning": palette.Warning = col; break;
                        case "danger": palette.Danger = col; break;
                    }
                }
            }
            return true;
        }
        error = Invalid("Theme must be a theme name string or a palette map.");
        return false;
    }

    private static bool GetThemes(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        var items = new WebLingoValue[BuiltInThemeNames.Length];
        heap.AddRoots(items);
        try
        {
            for (var i = 0; i < BuiltInThemeNames.Length; i++)
            {
                if (!heap.TryAllocateString(BuiltInThemeNames[i], out items[i], out error)) return false;
            }
            return heap.TryAllocateArray(items, 0, items.Length, out result, out error);
        }
        finally
        {
            heap.RemoveLastRoots(items);
        }
    }

    private static bool SetGlobalTheme(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryResolvePalette(a[0], heap, out var pal, out error)) return false;
        UiSession.RunOnUiThread(() => ThemeManager.SetCustomTheme(pal));
        return true;
    }

    private static bool ResetGlobalTheme(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        error = null;
        UiSession.RunOnUiThread(() => ThemeManager.ResetToSystem());
        return true;
    }

    // Observable
    private bool ConstructObservable(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        var init = a[1];
        UiComponent obs;
        if (init.Kind == WebLingoValueKind.Boolean)
        {
            var bv = init.AsBoolean;
            obs = UiSession.RunOnUiThread<UiComponent>(() => new ObservableBool(bv, null));
        }
        else if (init.Kind == WebLingoValueKind.Int64)
        {
            var iv = (int)init.AsInt64;
            obs = UiSession.RunOnUiThread<UiComponent>(() => new ObservableInt(iv, null));
        }
        else if (init.Kind == WebLingoValueKind.Binary64)
        {
            var fv = (float)init.AsBinary64;
            obs = UiSession.RunOnUiThread<UiComponent>(() => new ObservableFloat(fv, null));
        }
        else
        {
            var sv = init.Kind == WebLingoValueKind.String ? heap.GetString(init) : "";
            obs = UiSession.RunOnUiThread<UiComponent>(() => new ObservableString(sv, null));
        }
        var handle = new UiHostHandle(obs, ownsTarget: true);
        if (_observableClass.TrySetHostObject(a[0], handle, heap, out error)) return true;
        handle.Dispose();
        return false;
    }

    private bool ObservableGetValue(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetHandle(a[0], heap, out var handle, out error)) return false;
        return TryReadObservableValue(handle.Target!, heap, out result, out error);
    }

    private bool ObservableSetValue(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetHandle(a[0], heap, out var handle, out error)) return false;
        return TryWriteObservableValue(handle.Target!, a[1], silent: false, heap, out error);
    }

    private bool ObservableSetSilent(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetHandle(a[0], heap, out var handle, out error)) return false;
        return TryWriteObservableValue(handle.Target!, a[1], silent: true, heap, out error);
    }

    private bool ObservableNotifyChanged(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetHandle(a[0], heap, out var handle, out error)) return false;
        var target = handle.Target!;
        UiSession.RunOnUiThread(() =>
        {
            if (target is ObservableString os) os.NotifyChanged();
            else if (target is ObservableInt oi) oi.NotifyChanged();
            else if (target is ObservableBool ob) ob.NotifyChanged();
            else if (target is ObservableFloat of) of.NotifyChanged();
        });
        return true;
    }

    private static bool TryReadObservableValue(UiComponent target, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        error = null;
        if (target is ObservableString os) return heap.TryAllocateString(UiSession.RunOnUiThread(() => os.Value ?? ""), out result, out error);
        if (target is ObservableInt oi) { result = WebLingoValue.FromInt64(UiSession.RunOnUiThread(() => oi.Value)); return true; }
        if (target is ObservableBool ob) { result = WebLingoValue.FromBoolean(UiSession.RunOnUiThread(() => ob.Value)); return true; }
        if (target is ObservableFloat of) { result = WebLingoValue.FromBinary64(UiSession.RunOnUiThread(() => (double)of.Value)); return true; }
        error = Invalid("Expected a ui:native Observable instance.");
        return false;
    }

    private static bool TryWriteObservableValue(UiComponent target, WebLingoValue value, bool silent, WebLingoHeap heap, out WebLingoRuntimeError? error)
    {
        error = null;
        if (target is ObservableString os)
        {
            var sv = ValueToCellText(value, heap);
            UiSession.RunOnUiThread(() => { if (silent) os.SetSilent(sv); else os.Value = sv; });
            return true;
        }
        if (target is ObservableInt oi)
        {
            if (value.Kind != WebLingoValueKind.Int64) { error = Invalid("ObservableInt value must be an integer."); return false; }
            var iv = (int)value.AsInt64;
            UiSession.RunOnUiThread(() => { if (silent) oi.SetSilent(iv); else oi.Value = iv; });
            return true;
        }
        if (target is ObservableBool ob)
        {
            if (value.Kind != WebLingoValueKind.Boolean) { error = Invalid("ObservableBool value must be a Boolean."); return false; }
            var bv = value.AsBoolean;
            UiSession.RunOnUiThread(() => { if (silent) ob.SetSilent(bv); else ob.Value = bv; });
            return true;
        }
        if (target is ObservableFloat of)
        {
            if (!TryAsFloat(value, out var fv)) { error = Invalid("ObservableFloat value must be a number."); return false; }
            UiSession.RunOnUiThread(() => { if (silent) of.SetSilent(fv); else of.Value = fv; });
            return true;
        }
        error = Invalid("Expected a ui:native Observable instance.");
        return false;
    }

    private bool ObservableSubscribeChange(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetHandle(a[0], heap, out var handle, out error)) return false;
        if (!heap.IsCallable(a[1])) { error = new WebLingoArgument("onChange", 0, 1, "the handler", "a function").Wrong(a[1], heap); return false; }
        var target = handle.Target!;
        var sub = new UiSubscription(UiSession.AllocateSubscriptionId(), "change");
        var hooked = UiSession.RunOnUiThread(() =>
        {
            if (target is ObservableString os)
            {
                NotifyHandler h = _ => sub.Enqueue(new UiEventPayload("change", os.Name ?? "", "Observable", os.Value));
                os.Changed += h;
                sub.SetUnhook(() => os.Changed -= h);
                return true;
            }
            if (target is ObservableInt oi)
            {
                NotifyHandler h = _ => sub.Enqueue(new UiEventPayload("change", oi.Name ?? "", "Observable", intValue: oi.Value));
                oi.Changed += h;
                sub.SetUnhook(() => oi.Changed -= h);
                return true;
            }
            if (target is ObservableBool ob)
            {
                NotifyHandler h = _ => sub.Enqueue(new UiEventPayload("change", ob.Name ?? "", "Observable", boolValue: ob.Value));
                ob.Changed += h;
                sub.SetUnhook(() => ob.Changed -= h);
                return true;
            }
            if (target is ObservableFloat of)
            {
                NotifyHandler h = _ => sub.Enqueue(new UiEventPayload("change", of.Name ?? "", "Observable", of.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                of.Changed += h;
                sub.SetUnhook(() => of.Changed -= h);
                return true;
            }
            return false;
        });
        if (!hooked)
        {
            sub.Close();
            error = Invalid("Expected a ui:native Observable instance.");
            return false;
        }
        handle.AddSubscription(sub);
        result = WebLingoValue.FromInt64(sub.Id);
        return true;
    }

    private bool ObservableUnsubscribeChange(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetHandle(a[0], heap, out var handle, out error)) return false;
        handle.Unsubscribe("change");
        return true;
    }

    // Two-way data binding: ui.bind(control, prop, observable, mode?)
    private bool BindControlToObservable(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetControl(a[0], heap, out _, out var ctrl, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.String) { error = Invalid("bind property name must be a string."); return false; }
        if (!TryGetHandle(a[2], heap, out var obsHandle, out error)) return false;
        var prop = heap.GetString(a[1]);
        var modeStr = a[3].Kind == WebLingoValueKind.String ? heap.GetString(a[3]) : "twoWay";
        if (!BindNativeProperty(ctrl, prop, obsHandle.Target!, modeStr, out error)) return false;
        result = WebLingoValue.True;
        return true;
    }

    private static bool BindNativeProperty(UiControl ctrl, string prop, UiComponent obs, string modeStr, out WebLingoRuntimeError? error)
    {
        error = null;
        var mode = modeStr.ToLowerInvariant();
        var toTarget = mode is "oneway" or "twoway" or "onetime";
        var listenSource = mode is "oneway" or "twoway";
        var toSource = mode is "twoway" or "onewaytosource";
        var propKey = prop.ToLowerInvariant();
        var syncing = false;

        if (obs is ObservableString os)
        {
            UiSession.RunOnUiThread(() =>
            {
                System.Action pushToCtrl = () =>
                {
                    if (syncing || ctrl.IsDisposing) return;
                    syncing = true;
                    try
                    {
                        if (propKey == "text" || propKey == "title") ctrl.Text = os.Value ?? "";
                        else ControlPropertyInspector.SetProperty(ctrl, prop, os.Value ?? "");
                    }
                    finally { syncing = false; }
                };
                if (toTarget) pushToCtrl();
                if (listenSource) os.Changed += _ => pushToCtrl();
                if (toSource)
                {
                    ctrl.TextChanged += _ =>
                    {
                        if (syncing || os.IsDisposing) return;
                        syncing = true;
                        try { os.Value = ctrl.Text ?? ""; }
                        finally { syncing = false; }
                    };
                }
            });
            return true;
        }
        if (obs is ObservableBool ob)
        {
            UiSession.RunOnUiThread(() =>
            {
                System.Action pushToCtrl = () =>
                {
                    if (syncing || ctrl.IsDisposing) return;
                    syncing = true;
                    try
                    {
                        if (propKey == "checked" && ctrl is CheckBox chk) chk.Checked = ob.Value;
                        else if (propKey == "checked" && ctrl is RadioButton rad) rad.Checked = ob.Value;
                        else if (propKey == "visible") ctrl.Visible = ob.Value;
                        else if (propKey == "enabled") ctrl.Enabled = ob.Value;
                    }
                    finally { syncing = false; }
                };
                if (toTarget) pushToCtrl();
                if (listenSource) ob.Changed += _ => pushToCtrl();
                if (toSource && propKey == "checked")
                {
                    if (ctrl is CheckBox chk2)
                    {
                        chk2.CheckedChanged += _ =>
                        {
                            if (syncing || ob.IsDisposing) return;
                            syncing = true;
                            try { ob.Value = chk2.Checked; }
                            finally { syncing = false; }
                        };
                    }
                    else if (ctrl is RadioButton rad2)
                    {
                        rad2.CheckedChanged += _ =>
                        {
                            if (syncing || ob.IsDisposing) return;
                            syncing = true;
                            try { ob.Value = rad2.Checked; }
                            finally { syncing = false; }
                        };
                    }
                }
            });
            return true;
        }
        if (obs is ObservableInt oi)
        {
            UiSession.RunOnUiThread(() =>
            {
                System.Action pushToCtrl = () =>
                {
                    if (syncing || ctrl.IsDisposing) return;
                    syncing = true;
                    try
                    {
                        if (propKey == "value" && ctrl is ProgressBar pb) pb.Value = oi.Value;
                        else if (propKey == "value" && ctrl is NumericUpDown nud) nud.Value = oi.Value;
                        else if (propKey == "value" && ctrl is TrackBar tb) tb.Value = oi.Value;
                        else if (propKey == "selectedindex" && ctrl is ListBox lb) lb.SelectedIndex = oi.Value;
                        else if (propKey == "selectedindex" && ctrl is ComboBox cb) cb.SelectedIndex = oi.Value;
                        else if (propKey == "text") ctrl.Text = oi.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    }
                    finally { syncing = false; }
                };
                if (toTarget) pushToCtrl();
                if (listenSource) oi.Changed += _ => pushToCtrl();
                if (toSource)
                {
                    if (ctrl is NumericUpDown nud2) nud2.ValueChanged += _ => { if (!syncing && !oi.IsDisposing) { syncing = true; try { oi.Value = nud2.Value; } finally { syncing = false; } } };
                    else if (ctrl is TrackBar tb2) tb2.ValueChanged += _ => { if (!syncing && !oi.IsDisposing) { syncing = true; try { oi.Value = tb2.Value; } finally { syncing = false; } } };
                    else if (ctrl is ListBox lb2) lb2.SelectedIndexChanged += _ => { if (!syncing && !oi.IsDisposing) { syncing = true; try { oi.Value = lb2.SelectedIndex; } finally { syncing = false; } } };
                    else if (ctrl is ComboBox cb2) cb2.SelectedIndexChanged += _ => { if (!syncing && !oi.IsDisposing) { syncing = true; try { oi.Value = cb2.SelectedIndex; } finally { syncing = false; } } };
                }
            });
            return true;
        }
        if (obs is ObservableFloat of)
        {
            UiSession.RunOnUiThread(() =>
            {
                System.Action pushToCtrl = () =>
                {
                    if (syncing || ctrl.IsDisposing) return;
                    syncing = true;
                    try { ctrl.Text = of.Value.ToString(System.Globalization.CultureInfo.InvariantCulture); }
                    finally { syncing = false; }
                };
                if (toTarget) pushToCtrl();
                if (listenSource) of.Changed += _ => pushToCtrl();
            });
            return true;
        }
        error = Invalid("bind requires an Observable instance.");
        return false;
    }

    // form.bindModel(modelMap)
    private bool FormBindModel(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetForm(a[0], heap, out _, out var form, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Map) { error = Invalid("bindModel expects a map of binding names to Observable instances."); return false; }
        var meta = GetFormMetadata(form);
        if (meta is null || meta.Bindings.Count == 0)
        {
            result = WebLingoValue.FromInt64(0);
            return true;
        }
        var obsByPath = new Dictionary<string, UiComponent>(StringComparer.OrdinalIgnoreCase);
        var count = heap.MapCount(a[1]);
        for (var i = 0; i < count; i++)
        {
            var (k, v) = heap.MapEntryAt(a[1], i);
            if (k.Kind == WebLingoValueKind.String && TryGetHandle(v, heap, out var h, out _))
                obsByPath[heap.GetString(k)] = h.Target!;
        }
        var bound = 0;
        for (var i = 0; i < meta.Bindings.Count; i++)
        {
            var decl = meta.Bindings[i];
            if (!obsByPath.TryGetValue(decl.Path, out var obs)) continue;
            var found = UiSession.RunOnUiThread(() => FindRecursive(form, decl.ControlName));
            if (found is UiControl ctrl && BindNativeProperty(ctrl, decl.PropertyName, obs, decl.Mode, out error))
                bound++;
            else if (error is not null)
                return false;
        }
        result = WebLingoValue.FromInt64(bound);
        return true;
    }

    // form.__eventBindings() used by Form.wlg bindHandlers(controller)
    private bool FormGetEventBindings(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetForm(a[0], heap, out _, out var form, out error)) return false;
        var meta = GetFormMetadata(form);
        if (meta is null || meta.Events.Count == 0)
            return heap.TryAllocateArray([], 0, 0, out result, out error);
        var items = new WebLingoValue[meta.Events.Count];
        heap.AddRoots(items);
        try
        {
            for (var i = 0; i < meta.Events.Count; i++)
            {
                var ev = meta.Events[i];
                var entries = new WebLingoValue[6];
                heap.AddRoots(entries);
                try
                {
                    if (!heap.TryAllocateString("control", out entries[0], out error)) return false;
                    if (!heap.TryAllocateString(ev.ControlName, out entries[1], out error)) return false;
                    if (!heap.TryAllocateString("event", out entries[2], out error)) return false;
                    if (!heap.TryAllocateString(ev.EventName, out entries[3], out error)) return false;
                    if (!heap.TryAllocateString("handler", out entries[4], out error)) return false;
                    if (!heap.TryAllocateString(ev.HandlerName, out entries[5], out error)) return false;
                    if (!heap.TryAllocateMap(entries, 0, 3, out items[i], out error)) return false;
                }
                finally
                {
                    heap.RemoveLastRoots(entries);
                }
            }
            return heap.TryAllocateArray(items, 0, items.Length, out result, out error);
        }
        finally
        {
            heap.RemoveLastRoots(items);
        }
    }
}
#endif
