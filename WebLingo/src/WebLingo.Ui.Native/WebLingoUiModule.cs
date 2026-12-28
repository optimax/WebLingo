#if NATIVE_CSHARP
using System.Collections.Generic;
using System.IO;
using Native.UI.Multiplatform;
using Native.UI.Multiplatform.Controls;
using Native.UI.Multiplatform.Data;
using Native.UI.Multiplatform.Design;
using Native.UI.Multiplatform.Dialogs;
using Native.UI.Multiplatform.Drawing;
using Native.UI.Multiplatform.Editing;
using WebLingo.Core;
using WebLingo.Runtime;
using UiApp = Native.UI.Multiplatform.Application;
using UiColor = Native.UI.Multiplatform.Drawing.Color;
using UiComponent = Native.UI.Multiplatform.Component;
using UiControl = Native.UI.Multiplatform.Control;
using UiForm = Native.UI.Multiplatform.Form;
using UiTimer = Native.UI.Multiplatform.Timer;

namespace WebLingo.Ui.Native;

public sealed partial class WebLingoUiModule : IWebLingoNativeModule
{
    private static readonly string[] Tier1ControlTypes =
    [
        "Label", "Button", "TextBox", "CheckBox", "RadioButton",
        "ComboBox", "ListBox", "ProgressBar", "Panel", "StackPanel",
        "GridPanel", "WrapPanel", "DockPanel", "ScrollBox", "GroupBox",
        "TabControl", "TabPage", "SplitContainer", "Card", "Border"
    ];

    private WebLingoNativeClass _controlClass = null!;
    private WebLingoNativeClass _formClass = null!;
    private WebLingoNativeClass _timerClass = null!;
    private readonly Dictionary<string, WebLingoNativeClass> _controlClasses = new(StringComparer.Ordinal);
    private readonly List<WebLingoNativeClass> _allHandles = new();

    public void Register(IWebLingoNativeRegistry registry)
    {
        registry.MakesErrors();

        _controlClass = registry.Class("Control").DeclareMadeByModule();
        _controlClass.DeclareConstructor(2, 1, ConstructGenericControl);
        RegisterControlMembers(_controlClass);
        _allHandles.Add(_controlClass);

        _formClass = registry.Class("Form").DeclareMadeByModule();
        _formClass.DeclareConstructor(1, 1, ConstructForm);
        RegisterControlMembers(_formClass);
        RegisterFormMembers(_formClass);
        _controlClasses["Form"] = _formClass;
        _allHandles.Add(_formClass);

        foreach (var typeName in Tier1ControlTypes)
        {
            var capturedType = typeName;
            var cls = registry.Class(typeName).DeclareMadeByModule();
            cls.DeclareConstructor(1, 1, (ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error) =>
                ConstructTypedControl(cls, capturedType, a, heap, out result, out error));
            RegisterControlMembers(cls);
            _controlClasses[typeName] = cls;
            _allHandles.Add(cls);
        }

        _timerClass = registry.Class("Timer").DeclareMadeByModule();
        RegisterTimerMembers(_timerClass);
        _allHandles.Add(_timerClass);

        RegisterMenusBarsAndTray(registry);
        RegisterRichControls(registry);

        registry.Function("run", 1, RunForm);
        registry.Function("exit", 0, ExitLoop);
        registry.Function("loadForm", 1, LoadForm);
        registry.Function("parseForm", 1, ParseForm);
        registry.Function("create", 2, 1, CreateControlFunc);
        registry.Function("themeMode", 0, GetThemeMode);
        registry.Function("setThemeMode", 1, SetThemeMode);
        registry.Function("isDarkMode", 0, IsDarkMode);
        registry.Function("platform", 0, GetPlatform);

        registry.Function("messageBox", 4, 3, ShowMessageBox);
        registry.Function("info", 2, 1, (ReadOnlySpan<WebLingoValue> a, WebLingoHeap h, out WebLingoValue r, out WebLingoRuntimeError? e) =>
            ShowSimpleDialog(MessageBoxButtons.Ok, MessageBoxIcon.Information, "Information", a, h, out r, out e));
        registry.Function("warning", 2, 1, (ReadOnlySpan<WebLingoValue> a, WebLingoHeap h, out WebLingoValue r, out WebLingoRuntimeError? e) =>
            ShowSimpleDialog(MessageBoxButtons.Ok, MessageBoxIcon.Warning, "Warning", a, h, out r, out e));
        registry.Function("error", 2, 1, (ReadOnlySpan<WebLingoValue> a, WebLingoHeap h, out WebLingoValue r, out WebLingoRuntimeError? e) =>
            ShowSimpleDialog(MessageBoxButtons.Ok, MessageBoxIcon.Error, "Error", a, h, out r, out e));
        registry.Function("confirm", 2, 1, ShowConfirm);
        registry.Function("confirmSave", 2, 2, ShowConfirmSave);
        registry.Function("openFile", 1, 1, ShowOpenFile);
        registry.Function("saveFile", 1, 1, ShowSaveFile);
        registry.Function("selectFolder", 1, 1, ShowSelectFolder);
        registry.Function("chooseColor", 1, 1, ShowChooseColor);
        registry.Function("chooseFont", 1, 1, ShowChooseFont);

        registry.Function("clipboardGet", 0, ClipboardGet);
        registry.Function("clipboardSet", 1, ClipboardSet);
        registry.Function("clipboardClear", 0, ClipboardClear);
        registry.Function("screens", 0, GetScreens);
        registry.Function("primaryScreen", 0, GetPrimaryScreen);
    }

    private void RegisterControlMembers(WebLingoNativeClass cls)
    {
        cls
            .DeclareMethod("add", 1, ControlAdd)
            .DeclareMethod("remove", 1, ControlRemove)
            .DeclareMethod("children", 0, ControlChildren)
            .DeclareMethod("find", 1, ControlFind)
            .DeclareMethod("get", 1, ControlGetProp)
            .DeclareMethod("set", 2, ControlSetProp)
            .DeclareMethod("properties", 0, ControlProperties)
            .DeclareMethod("focus", 0, ControlFocus)
            .DeclareMethod("invalidate", 0, ControlInvalidate)
            .DeclareMethod("performClick", 0, ControlPerformClick)
            .DeclareMethod("setContextMenu", 1, ControlSetContextMenu)
            .DeclareMethod("dispose", 0, ControlDispose)
            .DeclareMethod("__subscribe", 2, ControlSubscribe)
            .DeclareMethod("__unsubscribe", 1, ControlUnsubscribe)
            .DeclareMethod("__nextEvent", 1, ControlNextEvent)
            .DeclareFallback(ControlFallbackGet, ControlFallbackSet, ControlFallbackCall)
            .DeclareWebLingoMethods(WebLingoSources.Control);
    }

    private void RegisterFormMembers(WebLingoNativeClass cls)
    {
        cls
            .DeclareMethod("show", 0, FormShow)
            .DeclareMethod("hide", 0, FormHide)
            .DeclareMethod("close", 0, FormClose)
            .DeclareMethod("showModal", 1, 1, FormShowModal)
            .DeclareMethod("renderToBitmap", 1, 1, FormRenderToBitmap)
            .DeclareMethod("setMenu", 1, FormSetMenu)
            .DeclareMethod("clearMenu", 0, FormClearMenu)
            .DeclareMethod("setTheme", 1, FormSetTheme)
            .DeclareMethod("clearTheme", 0, FormClearTheme);
    }

    private void RegisterTimerMembers(WebLingoNativeClass cls)
    {
        cls
            .DeclareConstructor(1, 1, ConstructTimer)
            .DeclareProperty("interval", TimerGetInterval, TimerSetInterval)
            .DeclareProperty("enabled", TimerGetEnabled, TimerSetEnabled)
            .DeclareMethod("start", 0, TimerStart)
            .DeclareMethod("stop", 0, TimerStop)
            .DeclareMethod("dispose", 0, ControlDispose)
            .DeclareMethod("__subscribeTick", 1, TimerSubscribeTick)
            .DeclareMethod("__unsubscribeTick", 0, TimerUnsubscribeTick)
            .DeclareMethod("__nextTick", 1, ControlNextEvent)
            .DeclareWebLingoMethods(WebLingoSources.Timer);
    }

    private bool TryGetHandle(WebLingoValue instance, WebLingoHeap heap, out UiHostHandle handle, out WebLingoRuntimeError? error)
    {
        for (var i = 0; i < _allHandles.Count; i++)
        {
            if (_allHandles[i].TryGetHostObject<UiHostHandle>(instance, heap, out handle!, out _))
            {
                if (!handle.IsAlive)
                {
                    error = Invalid("The UI object has been disposed.");
                    return false;
                }
                error = null;
                return true;
            }
        }
        handle = null!;
        error = Invalid("Expected a ui:native object instance.");
        return false;
    }

    private bool TryGetTyped<T>(WebLingoValue instance, WebLingoHeap heap, string typeLabel,
        out UiHostHandle handle, out T target, out WebLingoRuntimeError? error) where T : UiComponent
    {
        target = null!;
        if (!TryGetHandle(instance, heap, out handle, out error)) return false;
        if (handle.Target is not T typed)
        {
            error = Invalid($"Expected a ui:native {typeLabel} instance.");
            return false;
        }
        target = typed;
        return true;
    }

    private bool TryGetControl(WebLingoValue instance, WebLingoHeap heap, out UiHostHandle handle, out UiControl control, out WebLingoRuntimeError? error)
    {
        control = null!;
        if (!TryGetHandle(instance, heap, out handle, out error)) return false;
        if (handle.Target is not UiControl ctrl)
        {
            error = Invalid("Expected a ui:native visual control.");
            return false;
        }
        control = ctrl;
        return true;
    }

    private bool TryGetForm(WebLingoValue instance, WebLingoHeap heap, out UiHostHandle handle, out UiForm form, out WebLingoRuntimeError? error)
    {
        form = null!;
        if (!TryGetHandle(instance, heap, out handle, out error)) return false;
        if (handle.Target is not UiForm f)
        {
            error = Invalid("Expected a ui:native Form instance.");
            return false;
        }
        form = f;
        return true;
    }

    private bool TryWrapControl(UiControl control, bool owns, WebLingoHeap heap, out WebLingoValue instance, out WebLingoRuntimeError? error)
    {
        var typeName = control is CodeEditor
            ? "CodeEditor"
            : ControlPropertyInspector.GetControlTypeName(control);
        var cls = _controlClasses.TryGetValue(typeName, out var exact) ? exact : _controlClass;
        if (!cls.TryMakeOwn(heap, out instance, out error)) return false;
        var handle = new UiHostHandle(control, owns);
        if (cls.TrySetHostObject(instance, handle, heap, out error)) return true;
        handle.Dispose();
        return false;
    }

    private bool ConstructForm(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        var opts = a[1];
        var form = UiSession.RunOnUiThread(() => new UiForm(null));
        var ok = true;
        WebLingoRuntimeError? applyErr = null;
        UiSession.RunOnUiThread(() => { ok = UiPropertyBridge.TryApplyMap(form, opts, heap, out applyErr); });
        if (!ok)
        {
            UiSession.RunOnUiThread(() => { if (!form.IsDisposing) Object.Free(form); });
            error = applyErr;
            return false;
        }
        var handle = new UiHostHandle(form, ownsTarget: true);
        if (_formClass.TrySetHostObject(a[0], handle, heap, out error)) return true;
        handle.Dispose();
        return false;
    }

    private bool ConstructTypedControl(WebLingoNativeClass cls, string typeName, ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap,
        out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        var opts = a[1];
        var ctrl = UiSession.RunOnUiThread(() => NuiformHydrator.CreateControl(typeName, null));
        if (ctrl is null)
        {
            error = Invalid($"Unknown control type '{typeName}'.");
            return false;
        }
        var ok = true;
        WebLingoRuntimeError? applyErr = null;
        UiSession.RunOnUiThread(() => { ok = UiPropertyBridge.TryApplyMap(ctrl, opts, heap, out applyErr); });
        if (!ok)
        {
            UiSession.RunOnUiThread(() => { if (!ctrl.IsDisposing) Object.Free(ctrl); });
            error = applyErr;
            return false;
        }
        var handle = new UiHostHandle(ctrl, ownsTarget: true);
        if (cls.TrySetHostObject(a[0], handle, heap, out error)) return true;
        handle.Dispose();
        return false;
    }

    private bool ConstructGenericControl(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (a[1].Kind != WebLingoValueKind.String)
        {
            error = new WebLingoArgument("Control", 0, 2, "the control type name", "a string").Wrong(a[1], heap);
            return false;
        }
        var typeName = heap.GetString(a[1]);
        var opts = a[2];
        var ctrl = UiSession.RunOnUiThread(() => NuiformHydrator.CreateControl(typeName, null));
        if (ctrl is null)
        {
            error = Invalid($"Unknown control type '{typeName}'.");
            return false;
        }
        var ok = true;
        WebLingoRuntimeError? applyErr = null;
        UiSession.RunOnUiThread(() => { ok = UiPropertyBridge.TryApplyMap(ctrl, opts, heap, out applyErr); });
        if (!ok)
        {
            UiSession.RunOnUiThread(() => { if (!ctrl.IsDisposing) Object.Free(ctrl); });
            error = applyErr;
            return false;
        }
        var handle = new UiHostHandle(ctrl, ownsTarget: true);
        if (_controlClass.TrySetHostObject(a[0], handle, heap, out error)) return true;
        handle.Dispose();
        return false;
    }

    private bool CreateControlFunc(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (a[0].Kind != WebLingoValueKind.String)
        {
            error = new WebLingoArgument("create", 0, 2, "the control type name", "a string").Wrong(a[0], heap);
            return false;
        }
        var typeName = heap.GetString(a[0]);
        var opts = a[1];
        if (string.Equals(typeName, "Form", StringComparison.OrdinalIgnoreCase))
        {
            var form = UiSession.RunOnUiThread(() => new UiForm(null));
            var okF = true;
            WebLingoRuntimeError? errF = null;
            UiSession.RunOnUiThread(() => { okF = UiPropertyBridge.TryApplyMap(form, opts, heap, out errF); });
            if (!okF)
            {
                UiSession.RunOnUiThread(() => { if (!form.IsDisposing) Object.Free(form); });
                error = errF;
                return false;
            }
            return TryWrapControl(form, owns: true, heap, out result, out error);
        }
        var ctrl = UiSession.RunOnUiThread(() => NuiformHydrator.CreateControl(typeName, null));
        if (ctrl is null)
        {
            error = Invalid($"Unknown control type '{typeName}'.");
            return false;
        }
        var ok = true;
        WebLingoRuntimeError? applyErr = null;
        UiSession.RunOnUiThread(() => { ok = UiPropertyBridge.TryApplyMap(ctrl, opts, heap, out applyErr); });
        if (!ok)
        {
            UiSession.RunOnUiThread(() => { if (!ctrl.IsDisposing) Object.Free(ctrl); });
            error = applyErr;
            return false;
        }
        return TryWrapControl(ctrl, owns: true, heap, out result, out error);
    }

    private bool LoadForm(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (a[0].Kind != WebLingoValueKind.String)
        {
            error = new WebLingoArgument("loadForm", 0, 1, "the .nuiform file path", "a string").Wrong(a[0], heap);
            return false;
        }
        var path = heap.GetString(a[0]);
        string xml;
        try
        {
            xml = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            error = Invalid($"Cannot read .nuiform file '{path}': {ex.Message}");
            return false;
        }
        return TryHydrateXml(xml, heap, out result, out error);
    }

    private bool ParseForm(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (a[0].Kind != WebLingoValueKind.String)
        {
            error = new WebLingoArgument("parseForm", 0, 1, "the .nuiform XML", "a string").Wrong(a[0], heap);
            return false;
        }
        return TryHydrateXml(heap.GetString(a[0]), heap, out result, out error);
    }

    private bool TryHydrateXml(string xml, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        UiForm? form = null;
        string? parseErr = null;
        UiSession.RunOnUiThread(() =>
        {
            NuiformNode? root = null;
            try
            {
                root = NuiformMarkup.Parse(xml);
                form = NuiformHydrator.HydrateForm(root, null);
            }
            catch (Exception ex)
            {
                parseErr = ex.Message;
            }
            finally
            {
                if (root is not null) Object.Free(root);
            }
        });
        if (parseErr is not null || form is null)
        {
            error = Invalid($"Failed to parse .nuiform markup: {parseErr ?? "unknown error"}");
            return false;
        }
        return TryWrapControl(form, owns: true, heap, out result, out error);
    }

    private bool RunForm(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetForm(a[0], heap, out var handle, out var form, out error)) return false;
        if (heap.Scheduler is not { } scheduler)
        {
            error = Invalid("'run' requires a VM with an active task scheduler.");
            return false;
        }
        string? startErr = null;
        return scheduler.TryWaitForHost<bool>(
            done =>
            {
                if (!UiSession.TryStartRun(handle, form, () => done(true), out startErr))
                    done(false);
            },
            (bool ok, WebLingoHeap _, out WebLingoValue made, out WebLingoRuntimeError? failed) =>
            {
                made = WebLingoValue.Null;
                failed = ok ? null : Invalid(startErr ?? "Failed to start ui:native event loop.");
                return ok;
            }, out result, out error);
    }

    private static bool ExitLoop(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        error = null;
        UiSession.RequestExit();
        return true;
    }

    private bool ControlAdd(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetControl(a[0], heap, out var parentHandle, out var parent, out error)) return false;
        if (parent is not ContainerControl container)
        {
            error = Invalid($"Control '{ControlPropertyInspector.GetControlTypeName(parent)}' is not a container.");
            return false;
        }
        if (!TryGetControl(a[1], heap, out var childHandle, out var child, out error)) return false;
        UiSession.RunOnUiThread(() => { child.Parent = container; });
        parentHandle.AttachChild(childHandle);
        result = a[1];
        return true;
    }

    private bool ControlRemove(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetControl(a[0], heap, out var parentHandle, out var parent, out error)) return false;
        if (parent is not ContainerControl container)
        {
            error = Invalid($"Control '{ControlPropertyInspector.GetControlTypeName(parent)}' is not a container.");
            return false;
        }
        if (!TryGetControl(a[1], heap, out var childHandle, out var child, out error)) return false;
        UiSession.RunOnUiThread(() =>
        {
            if (child.Parent == container) child.Parent = null;
        });
        parentHandle.DetachChild(childHandle);
        return true;
    }

    private bool ControlChildren(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetControl(a[0], heap, out _, out var ctrl, out error)) return false;
        if (ctrl is not ContainerControl container)
            return heap.TryAllocateArray([], 0, 0, out result, out error);
        var list = UiSession.RunOnUiThread(() =>
        {
            var found = new UiControl[container.ControlCount];
            for (var i = 0; i < found.Length; i++) found[i] = container.GetControl(i);
            return found;
        });
        var values = new WebLingoValue[list.Length];
        heap.AddRoots(values);
        try
        {
            for (var i = 0; i < list.Length; i++)
            {
                if (!TryWrapControl(list[i], owns: false, heap, out values[i], out error)) return false;
            }
            return heap.TryAllocateArray(values, 0, values.Length, out result, out error);
        }
        finally
        {
            heap.RemoveLastRoots(values);
        }
    }

    private bool ControlFind(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetControl(a[0], heap, out _, out var root, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.String)
        {
            error = new WebLingoArgument("find", 0, 1, "the control name", "a string").Wrong(a[1], heap);
            return false;
        }
        var name = heap.GetString(a[1]);
        var found = UiSession.RunOnUiThread(() => FindRecursive(root, name));
        if (found is null)
        {
            result = WebLingoValue.Null;
            return true;
        }
        if (found is UiControl foundCtrl) return TryWrapControl(foundCtrl, owns: false, heap, out result, out error);
        if (found is UiTimer foundTimer)
        {
            if (!_timerClass.TryMakeOwn(heap, out result, out error)) return false;
            return _timerClass.TrySetHostObject(result, new UiHostHandle(foundTimer, ownsTarget: false), heap, out error);
        }
        if (TryWrapNonVisualPart3(found, heap, out result, out error)) return true;
        if (error is not null) return false;
        result = WebLingoValue.Null;
        return true;
    }

    private static UiComponent? FindRecursive(UiControl root, string name)
    {
        if (string.Equals(root.Name, name, StringComparison.Ordinal)) return root;
        if (root.FindComponent(name) is { } owned) return owned;
        if (root is ContainerControl container)
        {
            for (var i = 0; i < container.ControlCount; i++)
            {
                var found = FindRecursive(container.GetControl(i), name);
                if (found is not null) return found;
            }
        }
        return null;
    }

    private bool ControlGetProp(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetControl(a[0], heap, out _, out var ctrl, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.String)
        {
            error = new WebLingoArgument("get", 0, 1, "the property name", "a string").Wrong(a[1], heap);
            return false;
        }
        var name = heap.GetString(a[1]);
        var ok = false;
        WebLingoValue got = WebLingoValue.Null;
        WebLingoRuntimeError? getErr = null;
        UiSession.RunOnUiThread(() => { ok = UiPropertyBridge.TryGet(ctrl, name, heap, out got, out getErr); });
        result = got;
        error = getErr;
        return ok;
    }

    private bool ControlSetProp(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetControl(a[0], heap, out _, out var ctrl, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.String)
        {
            error = new WebLingoArgument("set", 0, 2, "the property name", "a string").Wrong(a[1], heap);
            return false;
        }
        var name = heap.GetString(a[1]);
        var ok = false;
        WebLingoRuntimeError? setErr = null;
        var val = a[2];
        UiSession.RunOnUiThread(() => { ok = UiPropertyBridge.TrySet(ctrl, name, val, heap, out setErr); });
        error = setErr;
        return ok;
    }

    private bool ControlFallbackGet(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error) =>
        ControlGetProp(a, heap, out result, out error);

    private bool ControlFallbackSet(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error) =>
        ControlSetProp(a, heap, out result, out error);

    private bool ControlFallbackCall(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        var name = a[1].Kind == WebLingoValueKind.String ? heap.GetString(a[1]) : "?";
        error = Invalid($"Control has no method '{name}'.");
        return false;
    }

    private bool ControlProperties(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetControl(a[0], heap, out _, out var ctrl, out error)) return false;
        var ok = false;
        WebLingoValue map = WebLingoValue.Null;
        WebLingoRuntimeError? mapErr = null;
        UiSession.RunOnUiThread(() => { ok = UiPropertyBridge.TryGetPropertiesMap(ctrl, heap, out map, out mapErr); });
        result = map;
        error = mapErr;
        return ok;
    }

    private bool ControlFocus(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetControl(a[0], heap, out _, out var ctrl, out error)) return false;
        UiSession.RunOnUiThread(() => ctrl.Focus());
        return true;
    }

    private bool ControlInvalidate(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetControl(a[0], heap, out _, out var ctrl, out error)) return false;
        UiSession.RunOnUiThread(() => ctrl.Invalidate());
        return true;
    }

    private bool ControlPerformClick(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetControl(a[0], heap, out _, out var ctrl, out error)) return false;
        if (ctrl is Button btn)
        {
            UiSession.RunOnUiThread(() => btn.PerformClick());
            return true;
        }
        error = Invalid($"Control '{ControlPropertyInspector.GetControlTypeName(ctrl)}' does not support performClick().");
        return false;
    }

    private bool ControlDispose(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        error = null;
        for (var i = 0; i < _allHandles.Count; i++)
        {
            if (_allHandles[i].TryGetHostObject<UiHostHandle>(a[0], heap, out var h, out _))
            {
                h.Dispose();
                return true;
            }
        }
        return true;
    }

    private bool ControlSubscribe(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetControl(a[0], heap, out var handle, out var ctrl, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.String)
        {
            error = new WebLingoArgument("on", 0, 2, "the event name", "a string").Wrong(a[1], heap);
            return false;
        }
        if (!heap.IsCallable(a[2]))
        {
            error = new WebLingoArgument("on", 1, 2, "the event handler", "a function").Wrong(a[2], heap);
            return false;
        }
        var eventName = heap.GetString(a[1]);
        var sub = new UiSubscription(UiSession.AllocateSubscriptionId(), eventName);
        var hooked = UiSession.RunOnUiThread(() => HookControlEvent(ctrl, eventName, sub));
        if (!hooked)
        {
            sub.Close();
            error = Invalid($"Control '{ControlPropertyInspector.GetControlTypeName(ctrl)}' does not support event '{eventName}'.");
            return false;
        }
        handle.AddSubscription(sub);
        result = WebLingoValue.FromInt64(sub.Id);
        return true;
    }

    private bool ControlUnsubscribe(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetHandle(a[0], heap, out var handle, out error)) return false;
        string? eventName = null;
        if (a[1].Kind == WebLingoValueKind.String) eventName = heap.GetString(a[1]);
        else if (a[1].Kind != WebLingoValueKind.Null)
        {
            error = new WebLingoArgument("off", 0, 1, "the event name", "a string or null").Wrong(a[1], heap);
            return false;
        }
        handle.Unsubscribe(eventName);
        return true;
    }

    private static bool ControlNextEvent(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (heap.Scheduler is not { } scheduler)
        {
            error = Invalid("Event listeners require a VM with an active task scheduler.");
            return false;
        }
        var id = a[1].Kind == WebLingoValueKind.Int64 ? (int)a[1].AsInt64 : -1;
        var sub = UiSession.FindSubscription(id);
        if (sub is null)
        {
            if (!heap.TryAllocateTask(out result, out error)) return false;
            scheduler.Complete(result, WebLingoValue.Null);
            return true;
        }
        return scheduler.TryWaitForHost<UiEventPayload?>(
            ready => sub.Next(ready),
            (UiEventPayload? payload, WebLingoHeap h, out WebLingoValue made, out WebLingoRuntimeError? failed) =>
                TryPayloadToMap(payload, h, out made, out failed),
            out result, out error);
    }

    private static bool HookControlEvent(UiControl ctrl, string eventName, UiSubscription sub)
    {
        var key = eventName.ToLowerInvariant();
        switch (key)
        {
            case "click":
            {
                NotifyHandler h = _ => sub.Enqueue(UiEventPayload.FromControl("click", ctrl));
                ctrl.Click += h;
                sub.SetUnhook(() => ctrl.Click -= h);
                return true;
            }
            case "doubleclick":
            {
                NotifyHandler h = _ => sub.Enqueue(UiEventPayload.FromControl("doubleClick", ctrl));
                ctrl.DoubleClick += h;
                sub.SetUnhook(() => ctrl.DoubleClick -= h);
                return true;
            }
            case "textchanged":
            {
                if (ctrl is CodeEditor ce)
                {
                    NotifyHandler h = _ => sub.Enqueue(UiEventPayload.FromControl("textChanged", ctrl));
                    ce.DocumentChanged += h;
                    sub.SetUnhook(() => ce.DocumentChanged -= h);
                    return true;
                }
                NotifyHandler h2 = _ => sub.Enqueue(UiEventPayload.FromControl("textChanged", ctrl));
                ctrl.TextChanged += h2;
                sub.SetUnhook(() => ctrl.TextChanged -= h2);
                return true;
            }
            case "checkedchanged":
                if (ctrl is CheckBox chk)
                {
                    NotifyHandler h = _ => sub.Enqueue(UiEventPayload.FromControl("checkedChanged", ctrl));
                    chk.CheckedChanged += h;
                    sub.SetUnhook(() => chk.CheckedChanged -= h);
                    return true;
                }
                if (ctrl is RadioButton rad)
                {
                    NotifyHandler h = _ => sub.Enqueue(UiEventPayload.FromControl("checkedChanged", ctrl));
                    rad.CheckedChanged += h;
                    sub.SetUnhook(() => rad.CheckedChanged -= h);
                    return true;
                }
                return false;
            case "selectedindexchanged":
            case "selectionchanged":
                if (ctrl is ListBox lb)
                {
                    NotifyHandler h = _ => sub.Enqueue(UiEventPayload.FromControl("selectionChanged", ctrl));
                    lb.SelectedIndexChanged += h;
                    sub.SetUnhook(() => lb.SelectedIndexChanged -= h);
                    return true;
                }
                if (ctrl is ComboBox cb)
                {
                    NotifyHandler h = _ => sub.Enqueue(UiEventPayload.FromControl("selectionChanged", ctrl));
                    cb.SelectedIndexChanged += h;
                    sub.SetUnhook(() => cb.SelectedIndexChanged -= h);
                    return true;
                }
                if (ctrl is ListView lv)
                {
                    NotifyHandler h = _ => sub.Enqueue(UiEventPayload.FromControl("selectionChanged", ctrl));
                    lv.SelectedIndexChanged += h;
                    sub.SetUnhook(() => lv.SelectedIndexChanged -= h);
                    return true;
                }
                if (ctrl is TreeView tv)
                {
                    NotifyHandler h = _ => sub.Enqueue(UiEventPayload.FromControl("selectionChanged", ctrl));
                    tv.SelectionChanged += h;
                    sub.SetUnhook(() => tv.SelectionChanged -= h);
                    return true;
                }
                if (ctrl is DataGrid dg)
                {
                    NotifyHandler h = _ => sub.Enqueue(new UiEventPayload("selectionChanged", ctrl.Name ?? "", "DataGrid", selectedIndex: dg.SelectedRow));
                    dg.SelectionChanged += h;
                    sub.SetUnhook(() => dg.SelectionChanged -= h);
                    return true;
                }
                return false;
            case "cellchanged":
                if (ctrl is DataGrid dgCell)
                {
                    CellHandler h = (UiComponent _, ref CellEvent ce) =>
                        sub.Enqueue(new UiEventPayload("cellChanged", ctrl.Name ?? "", "DataGrid", ce.Value, intValue: ce.ColumnIndex, selectedIndex: ce.RowIndex));
                    dgCell.CellValueChanged += h;
                    sub.SetUnhook(() => dgCell.CellValueChanged -= h);
                    return true;
                }
                return false;
            case "valuechanged":
                if (ctrl is NumericUpDown nud)
                {
                    NotifyHandler h = _ => sub.Enqueue(UiEventPayload.FromControl("valueChanged", ctrl));
                    nud.ValueChanged += h;
                    sub.SetUnhook(() => nud.ValueChanged -= h);
                    return true;
                }
                if (ctrl is TrackBar tb)
                {
                    NotifyHandler h = _ => sub.Enqueue(UiEventPayload.FromControl("valueChanged", ctrl));
                    tb.ValueChanged += h;
                    sub.SetUnhook(() => tb.ValueChanged -= h);
                    return true;
                }
                if (ctrl is DateTimePicker dtp)
                {
                    NotifyHandler h = _ => sub.Enqueue(UiEventPayload.FromControl("valueChanged", ctrl));
                    dtp.ValueChanged += h;
                    sub.SetUnhook(() => dtp.ValueChanged -= h);
                    return true;
                }
                return false;
            case "change":
                if (ctrl is CheckBox chkC)
                {
                    NotifyHandler h = _ => sub.Enqueue(UiEventPayload.FromControl("change", ctrl));
                    chkC.CheckedChanged += h;
                    sub.SetUnhook(() => chkC.CheckedChanged -= h);
                    return true;
                }
                if (ctrl is RadioButton radC)
                {
                    NotifyHandler h = _ => sub.Enqueue(UiEventPayload.FromControl("change", ctrl));
                    radC.CheckedChanged += h;
                    sub.SetUnhook(() => radC.CheckedChanged -= h);
                    return true;
                }
                if (ctrl is ListBox lbC)
                {
                    NotifyHandler h = _ => sub.Enqueue(UiEventPayload.FromControl("change", ctrl));
                    lbC.SelectedIndexChanged += h;
                    sub.SetUnhook(() => lbC.SelectedIndexChanged -= h);
                    return true;
                }
                if (ctrl is ComboBox cbC)
                {
                    NotifyHandler h = _ => sub.Enqueue(UiEventPayload.FromControl("change", ctrl));
                    cbC.SelectedIndexChanged += h;
                    sub.SetUnhook(() => cbC.SelectedIndexChanged -= h);
                    return true;
                }
                if (ctrl is NumericUpDown nudC)
                {
                    NotifyHandler h = _ => sub.Enqueue(UiEventPayload.FromControl("change", ctrl));
                    nudC.ValueChanged += h;
                    sub.SetUnhook(() => nudC.ValueChanged -= h);
                    return true;
                }
                if (ctrl is TrackBar tbC)
                {
                    NotifyHandler h = _ => sub.Enqueue(UiEventPayload.FromControl("change", ctrl));
                    tbC.ValueChanged += h;
                    sub.SetUnhook(() => tbC.ValueChanged -= h);
                    return true;
                }
                {
                    NotifyHandler h = _ => sub.Enqueue(UiEventPayload.FromControl("change", ctrl));
                    ctrl.TextChanged += h;
                    sub.SetUnhook(() => ctrl.TextChanged -= h);
                    return true;
                }
            case "gotfocus":
            {
                NotifyHandler h = _ => sub.Enqueue(UiEventPayload.FromControl("gotFocus", ctrl));
                ctrl.GotFocus += h;
                sub.SetUnhook(() => ctrl.GotFocus -= h);
                return true;
            }
            case "lostfocus":
            {
                NotifyHandler h = _ => sub.Enqueue(UiEventPayload.FromControl("lostFocus", ctrl));
                ctrl.LostFocus += h;
                sub.SetUnhook(() => ctrl.LostFocus -= h);
                return true;
            }
            case "shown":
                if (ctrl is UiForm fShown)
                {
                    NotifyHandler h = _ => sub.Enqueue(UiEventPayload.FromControl("shown", ctrl));
                    fShown.Shown += h;
                    sub.SetUnhook(() => fShown.Shown -= h);
                    return true;
                }
                return false;
            case "closing":
                if (ctrl is UiForm fClosing)
                {
                    ClosingHandler h = (UiComponent _, ref ClosingEvent _) => sub.Enqueue(UiEventPayload.FromControl("closing", ctrl));
                    fClosing.Closing += h;
                    sub.SetUnhook(() => fClosing.Closing -= h);
                    return true;
                }
                return false;
            case "closed":
                if (ctrl is UiForm fClosed)
                {
                    NotifyHandler h = _ => sub.Enqueue(UiEventPayload.FromControl("closed", ctrl));
                    fClosed.Closed += h;
                    sub.SetUnhook(() => fClosed.Closed -= h);
                    return true;
                }
                return false;
            default:
                return false;
        }
    }

    private static bool TryPayloadToMap(UiEventPayload? payload, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        error = null;
        if (payload is null) return true;
        var entries = new WebLingoValue[14];
        heap.AddRoots(entries);
        try
        {
            string[] keys = ["event", "targetName", "targetType", "text", "value", "checked", "selectedIndex"];
            for (var i = 0; i < keys.Length; i++)
            {
                if (!heap.TryAllocateString(keys[i], out entries[2 * i], out error)) return false;
            }
            if (!heap.TryAllocateString(payload.EventName, out entries[1], out error)) return false;
            if (!heap.TryAllocateString(payload.TargetName, out entries[3], out error)) return false;
            if (!heap.TryAllocateString(payload.TargetType, out entries[5], out error)) return false;
            if (payload.Text is not null && !heap.TryAllocateString(payload.Text, out entries[7], out error)) return false;
            entries[9] = payload.IntValue.HasValue ? WebLingoValue.FromInt64(payload.IntValue.Value) : WebLingoValue.Null;
            entries[11] = payload.BoolValue.HasValue ? WebLingoValue.FromBoolean(payload.BoolValue.Value) : WebLingoValue.Null;
            entries[13] = payload.SelectedIndex.HasValue ? WebLingoValue.FromInt64(payload.SelectedIndex.Value) : WebLingoValue.Null;
            return heap.TryAllocateMap(entries, 0, keys.Length, out result, out error);
        }
        finally
        {
            heap.RemoveLastRoots(entries);
        }
    }

    private bool FormShow(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetForm(a[0], heap, out _, out var form, out error)) return false;
        UiSession.RunOnUiThread(() => form.Show());
        return true;
    }

    private bool FormHide(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetForm(a[0], heap, out _, out var form, out error)) return false;
        UiSession.RunOnUiThread(() => form.Hide());
        return true;
    }

    private bool FormClose(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetForm(a[0], heap, out _, out var form, out error)) return false;
        UiSession.RunOnUiThread(() => form.Close());
        return true;
    }

    private bool FormShowModal(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetForm(a[0], heap, out _, out var form, out error)) return false;
        UiForm? owner = null;
        if (a[1].Kind != WebLingoValueKind.Null && !TryGetForm(a[1], heap, out _, out owner, out error)) return false;
        var dr = UiSession.RunOnUiThread(() => form.ShowModal(owner));
        return heap.TryAllocateString(dr.ToString().ToLowerInvariant(), out result, out error);
    }

    private bool FormRenderToBitmap(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetForm(a[0], heap, out _, out var form, out error)) return false;
        var dpi = 96f;
        if (a[1].Kind == WebLingoValueKind.Int64) dpi = a[1].AsInt64;
        else if (a[1].Kind == WebLingoValueKind.Binary64) dpi = (float)a[1].AsBinary64;
        else if (a[1].Kind != WebLingoValueKind.Null)
        {
            error = new WebLingoArgument("renderToBitmap", 0, 1, "the DPI", "a positive number").Wrong(a[1], heap);
            return false;
        }
        if (dpi <= 0f)
        {
            error = Invalid("DPI must be positive.");
            return false;
        }
        int width = 0, height = 0, stride = 0;
        byte[] pixels = [];
        UiSession.RunOnUiThread(() =>
        {
            var canvas = form.RenderToBitmap(dpi);
            try
            {
                width = Math.Max(1, (int)(form.ClientSize.Width * (double)dpi / 96.0 + 0.5));
                height = Math.Max(1, (int)(form.ClientSize.Height * (double)dpi / 96.0 + 0.5));
                stride = width * 4;
                pixels = new byte[stride * height];
                canvas.CopyPixelsBgra(pixels, stride);
            }
            finally
            {
                Object.Free(canvas);
            }
        });
        var entries = new WebLingoValue[8];
        heap.AddRoots(entries);
        try
        {
            if (!heap.TryAllocateString("width", out entries[0], out error)) return false;
            entries[1] = WebLingoValue.FromInt64(width);
            if (!heap.TryAllocateString("height", out entries[2], out error)) return false;
            entries[3] = WebLingoValue.FromInt64(height);
            if (!heap.TryAllocateString("stride", out entries[4], out error)) return false;
            entries[5] = WebLingoValue.FromInt64(stride);
            if (!heap.TryAllocateString("pixels", out entries[6], out error)) return false;
            if (!heap.TryAllocateBytes(pixels, out entries[7], out error)) return false;
            return heap.TryAllocateMap(entries, 0, 4, out result, out error);
        }
        finally
        {
            heap.RemoveLastRoots(entries);
        }
    }

    private bool FormSetTheme(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetForm(a[0], heap, out _, out var form, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.String)
        {
            error = new WebLingoArgument("setTheme", 0, 1, "the theme name", "\"light\" or \"dark\"").Wrong(a[1], heap);
            return false;
        }
        var name = heap.GetString(a[1]).ToLowerInvariant();
        if (name == "light") UiSession.RunOnUiThread(() => form.SetThemeOverride(ThemePalette.PlatformLight));
        else if (name == "dark") UiSession.RunOnUiThread(() => form.SetThemeOverride(ThemePalette.PlatformDark));
        else
        {
            error = Invalid($"Unknown theme '{name}'; expected \"light\" or \"dark\".");
            return false;
        }
        return true;
    }

    private bool FormClearTheme(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetForm(a[0], heap, out _, out var form, out error)) return false;
        UiSession.RunOnUiThread(() => form.ClearThemeOverride());
        return true;
    }

    private bool ConstructTimer(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        var interval = 100;
        if (a[1].Kind == WebLingoValueKind.Int64) interval = (int)Math.Max(1, a[1].AsInt64);
        else if (a[1].Kind != WebLingoValueKind.Null)
        {
            error = new WebLingoArgument("Timer", 0, 1, "the interval in milliseconds", "a positive integer").Wrong(a[1], heap);
            return false;
        }
        var timer = UiSession.RunOnUiThread(() => new UiTimer(null) { Interval = interval });
        var handle = new UiHostHandle(timer, ownsTarget: true);
        if (_timerClass.TrySetHostObject(a[0], handle, heap, out error)) return true;
        handle.Dispose();
        return false;
    }

    private bool TryGetTimer(WebLingoValue instance, WebLingoHeap heap, out UiHostHandle handle, out UiTimer timer, out WebLingoRuntimeError? error)
    {
        timer = null!;
        if (!TryGetHandle(instance, heap, out handle, out error)) return false;
        if (handle.Target is not UiTimer t)
        {
            error = Invalid("Expected a ui:native Timer instance.");
            return false;
        }
        timer = t;
        return true;
    }

    private bool TimerGetInterval(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTimer(a[0], heap, out _, out var timer, out error)) return false;
        result = WebLingoValue.FromInt64(UiSession.RunOnUiThread(() => timer.Interval));
        return true;
    }

    private bool TimerSetInterval(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTimer(a[0], heap, out _, out var timer, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Int64 || a[1].AsInt64 < 1)
        {
            error = Invalid("Timer.interval must be a positive integer.");
            return false;
        }
        var ms = (int)a[1].AsInt64;
        UiSession.RunOnUiThread(() => timer.Interval = ms);
        return true;
    }

    private bool TimerGetEnabled(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTimer(a[0], heap, out _, out var timer, out error)) return false;
        result = WebLingoValue.FromBoolean(UiSession.RunOnUiThread(() => timer.Enabled));
        return true;
    }

    private bool TimerSetEnabled(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTimer(a[0], heap, out _, out var timer, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Boolean)
        {
            error = Invalid("Timer.enabled must be a Boolean.");
            return false;
        }
        var en = a[1].AsBoolean;
        UiSession.RunOnUiThread(() => timer.Enabled = en);
        return true;
    }

    private bool TimerStart(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTimer(a[0], heap, out _, out var timer, out error)) return false;
        UiSession.RunOnUiThread(() => timer.Start());
        return true;
    }

    private bool TimerStop(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTimer(a[0], heap, out _, out var timer, out error)) return false;
        UiSession.RunOnUiThread(() => timer.Stop());
        return true;
    }

    private bool TimerSubscribeTick(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTimer(a[0], heap, out var handle, out var timer, out error)) return false;
        if (!heap.IsCallable(a[1]))
        {
            error = new WebLingoArgument("onTick", 0, 1, "the tick handler", "a function").Wrong(a[1], heap);
            return false;
        }
        var sub = new UiSubscription(UiSession.AllocateSubscriptionId(), "tick");
        UiSession.RunOnUiThread(() =>
        {
            NotifyHandler h = _ => sub.Enqueue(new UiEventPayload("tick", timer.Name ?? "", "Timer"));
            timer.Tick += h;
            sub.SetUnhook(() => timer.Tick -= h);
        });
        handle.AddSubscription(sub);
        result = WebLingoValue.FromInt64(sub.Id);
        return true;
    }

    private bool TimerUnsubscribeTick(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTimer(a[0], heap, out var handle, out _, out error)) return false;
        handle.Unsubscribe("tick");
        return true;
    }

    private static bool GetThemeMode(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error) =>
        heap.TryAllocateString(UiSession.RunOnUiThread(() => UiApp.ThemeMode.ToString().ToLowerInvariant()), out result, out error);

    private static bool SetThemeMode(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (a[0].Kind != WebLingoValueKind.String)
        {
            error = new WebLingoArgument("setThemeMode", 0, 1, "the theme mode", "\"system\", \"light\", or \"dark\"").Wrong(a[0], heap);
            return false;
        }
        var modeText = heap.GetString(a[0]).ToLowerInvariant();
        ThemeMode mode;
        if (modeText == "system") mode = ThemeMode.System;
        else if (modeText == "light") mode = ThemeMode.Light;
        else if (modeText == "dark") mode = ThemeMode.Dark;
        else
        {
            error = Invalid($"Unknown theme mode '{modeText}'; expected \"system\", \"light\", or \"dark\".");
            return false;
        }
        UiSession.RunOnUiThread(() => UiApp.ThemeMode = mode);
        error = null;
        return true;
    }

    private static bool IsDarkMode(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        error = null;
        result = WebLingoValue.FromBoolean(UiSession.RunOnUiThread(() => UiApp.IsDarkMode));
        return true;
    }

    private static bool GetPlatform(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        var name = UiApp.CurrentPlatform switch
        {
            PlatformKind.Windows => "windows",
            PlatformKind.MacOs => "macos",
            PlatformKind.Linux => "linux",
            _ => "unknown"
        };
        return heap.TryAllocateString(name, out result, out error);
    }

    private static bool ShowMessageBox(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (a[0].Kind != WebLingoValueKind.String)
        {
            error = new WebLingoArgument("messageBox", 0, 4, "the message", "a string").Wrong(a[0], heap);
            return false;
        }
        var message = heap.GetString(a[0]);
        var title = a[1].Kind == WebLingoValueKind.String ? heap.GetString(a[1]) : "";
        var buttons = ParseButtons(a[2].Kind == WebLingoValueKind.String ? heap.GetString(a[2]) : "ok");
        var icon = ParseIcon(a[3].Kind == WebLingoValueKind.String ? heap.GetString(a[3]) : "none");
        var dr = UiSession.RunOnUiThread(() => MessageBox.Show(UiApp.MainForm, message, title, buttons, icon));
        return heap.TryAllocateString(dr.ToString().ToLowerInvariant(), out result, out error);
    }

    private static bool ShowSimpleDialog(MessageBoxButtons buttons, MessageBoxIcon icon, string defaultTitle,
        ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (a[0].Kind != WebLingoValueKind.String)
        {
            error = Invalid("Dialog message must be a string.");
            return false;
        }
        var message = heap.GetString(a[0]);
        var title = a[1].Kind == WebLingoValueKind.String ? heap.GetString(a[1]) : defaultTitle;
        UiSession.RunOnUiThread(() => MessageBox.Show(UiApp.MainForm, message, title, buttons, icon));
        error = null;
        return true;
    }

    private static bool ShowConfirm(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (a[0].Kind != WebLingoValueKind.String)
        {
            error = new WebLingoArgument("confirm", 0, 2, "the message", "a string").Wrong(a[0], heap);
            return false;
        }
        var message = heap.GetString(a[0]);
        var title = a[1].Kind == WebLingoValueKind.String ? heap.GetString(a[1]) : "Confirm";
        result = WebLingoValue.FromBoolean(UiSession.RunOnUiThread(() => MessageBox.Confirm(UiApp.MainForm, message, title)));
        error = null;
        return true;
    }

    private static bool ShowConfirmSave(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        var message = a[0].Kind == WebLingoValueKind.String ? heap.GetString(a[0]) : "Do you want to save changes before closing?";
        var title = a[1].Kind == WebLingoValueKind.String ? heap.GetString(a[1]) : "Save Changes";
        var choice = UiSession.RunOnUiThread(() => MessageBox.ConfirmSave(UiApp.MainForm, message, title));
        var name = choice switch
        {
            SaveChoice.Save => "save",
            SaveChoice.DontSave => "dontSave",
            _ => "cancel"
        };
        return heap.TryAllocateString(name, out result, out error);
    }

    private static bool ShowOpenFile(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        error = null;
        var title = ReadOptString(a[0], "title", heap, "Open");
        var filter = ReadOptString(a[0], "filter", heap, "All Files (*.*)|*.*");
        var dir = ReadOptString(a[0], "initialDirectory", heap, "");
        var multi = ReadOptBool(a[0], "multiSelect", heap, false);
        var files = UiSession.RunOnUiThread(() =>
        {
            var dlg = new OpenFileDialog(null) { Title = title, Filter = filter, InitialDirectory = dir, MultiSelect = multi };
            try { return dlg.ShowDialog(UiApp.MainForm) == DialogResult.Ok ? dlg.FileNames : null; }
            finally { Object.Free(dlg); }
        });
        if (files is null) return true;
        if (!multi) return heap.TryAllocateString(files.Length > 0 ? files[0] : "", out result, out error);
        var items = new WebLingoValue[files.Length];
        heap.AddRoots(items);
        try
        {
            for (var i = 0; i < files.Length; i++)
            {
                if (!heap.TryAllocateString(files[i], out items[i], out error)) return false;
            }
            return heap.TryAllocateArray(items, 0, items.Length, out result, out error);
        }
        finally
        {
            heap.RemoveLastRoots(items);
        }
    }

    private static bool ShowSaveFile(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        error = null;
        var title = ReadOptString(a[0], "title", heap, "Save As");
        var filter = ReadOptString(a[0], "filter", heap, "All Files (*.*)|*.*");
        var defExt = ReadOptString(a[0], "defaultExt", heap, "");
        var dir = ReadOptString(a[0], "initialDirectory", heap, "");
        var name = ReadOptString(a[0], "fileName", heap, "");
        var selected = UiSession.RunOnUiThread(() =>
        {
            var dlg = new SaveFileDialog(null) { Title = title, Filter = filter, DefaultExt = defExt, InitialDirectory = dir, FileName = name };
            try { return dlg.ShowDialog(UiApp.MainForm) == DialogResult.Ok ? dlg.FileName : null; }
            finally { Object.Free(dlg); }
        });
        return selected is null || heap.TryAllocateString(selected, out result, out error);
    }

    private static bool ShowSelectFolder(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        error = null;
        var title = ReadOptString(a[0], "title", heap, "Select Folder");
        var dir = ReadOptString(a[0], "initialDirectory", heap, "");
        var selected = UiSession.RunOnUiThread(() =>
        {
            var dlg = new FolderDialog(null) { Title = title, InitialDirectory = dir };
            try { return dlg.ShowDialog(UiApp.MainForm) == DialogResult.Ok ? dlg.SelectedPath : null; }
            finally { Object.Free(dlg); }
        });
        return selected is null || heap.TryAllocateString(selected, out result, out error);
    }

    private static bool ShowChooseColor(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        error = null;
        var initial = UiColor.Black;
        if (a[0].Kind == WebLingoValueKind.String && UiColor.TryParse(heap.GetString(a[0]), out var parsed)) initial = parsed;
        var chosen = UiSession.RunOnUiThread(() =>
        {
            var dlg = new ColorDialog(null) { Color = initial };
            try
            {
                if (dlg.ShowDialog(UiApp.MainForm) != DialogResult.Ok) return (string?)null;
                var c = dlg.Color;
                return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            }
            finally { Object.Free(dlg); }
        });
        return chosen is null || heap.TryAllocateString(chosen, out result, out error);
    }

    private static bool ShowChooseFont(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        error = null;
        var chosen = UiSession.RunOnUiThread(() =>
        {
            var dlg = new FontDialog(null);
            try
            {
                if (dlg.ShowDialog(UiApp.MainForm) != DialogResult.Ok) return null;
                return dlg.Font;
            }
            finally { Object.Free(dlg); }
        });
        if (chosen is null) return true;
        var entries = new WebLingoValue[8];
        heap.AddRoots(entries);
        try
        {
            if (!heap.TryAllocateString("family", out entries[0], out error)) return false;
            if (!heap.TryAllocateString(chosen.Family ?? "", out entries[1], out error)) return false;
            if (!heap.TryAllocateString("size", out entries[2], out error)) return false;
            entries[3] = WebLingoValue.FromBinary64(chosen.SizeDip);
            if (!heap.TryAllocateString("bold", out entries[4], out error)) return false;
            entries[5] = WebLingoValue.FromBoolean(chosen.Weight >= FontWeight.Bold);
            if (!heap.TryAllocateString("italic", out entries[6], out error)) return false;
            entries[7] = WebLingoValue.FromBoolean(chosen.Style == FontStyle.Italic);
            return heap.TryAllocateMap(entries, 0, 4, out result, out error);
        }
        finally
        {
            heap.RemoveLastRoots(entries);
        }
    }

    private static bool ClipboardGet(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error) =>
        heap.TryAllocateString(UiSession.RunOnUiThread(() => Clipboard.GetText() ?? ""), out result, out error);

    private static bool ClipboardSet(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (a[0].Kind != WebLingoValueKind.String)
        {
            error = new WebLingoArgument("clipboardSet", 0, 1, "the text", "a string").Wrong(a[0], heap);
            return false;
        }
        var text = heap.GetString(a[0]);
        UiSession.RunOnUiThread(() => Clipboard.SetText(text));
        error = null;
        return true;
    }

    private static bool ClipboardClear(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        error = null;
        UiSession.RunOnUiThread(() => Clipboard.Clear());
        return true;
    }

    private static bool GetScreens(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        var screens = UiSession.RunOnUiThread(() => Screen.AllScreens);
        var items = new WebLingoValue[screens.Length];
        heap.AddRoots(items);
        try
        {
            for (var i = 0; i < screens.Length; i++)
            {
                if (!TryScreenToMap(screens[i], heap, out items[i], out error)) return false;
            }
            return heap.TryAllocateArray(items, 0, items.Length, out result, out error);
        }
        finally
        {
            heap.RemoveLastRoots(items);
        }
    }

    private static bool GetPrimaryScreen(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error) =>
        TryScreenToMap(UiSession.RunOnUiThread(() => Screen.PrimaryScreen), heap, out result, out error);

    private static bool TryScreenToMap(Screen screen, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        var entries = new WebLingoValue[10];
        heap.AddRoots(entries);
        try
        {
            if (!heap.TryAllocateString("deviceName", out entries[0], out error)) return false;
            if (!heap.TryAllocateString(screen.DeviceName ?? "", out entries[1], out error)) return false;
            if (!heap.TryAllocateString("bounds", out entries[2], out error)) return false;
            if (!TryRectToMap(screen.Bounds, heap, out entries[3], out error)) return false;
            if (!heap.TryAllocateString("workingArea", out entries[4], out error)) return false;
            if (!TryRectToMap(screen.WorkingArea, heap, out entries[5], out error)) return false;
            if (!heap.TryAllocateString("dpi", out entries[6], out error)) return false;
            entries[7] = WebLingoValue.FromInt64(screen.Dpi);
            if (!heap.TryAllocateString("primary", out entries[8], out error)) return false;
            entries[9] = WebLingoValue.FromBoolean(screen.Primary);
            return heap.TryAllocateMap(entries, 0, 5, out result, out error);
        }
        finally
        {
            heap.RemoveLastRoots(entries);
        }
    }

    private static bool TryRectToMap(Rect rect, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        var entries = new WebLingoValue[8];
        heap.AddRoots(entries);
        try
        {
            if (!heap.TryAllocateString("x", out entries[0], out error)) return false;
            entries[1] = WebLingoValue.FromInt64(rect.X);
            if (!heap.TryAllocateString("y", out entries[2], out error)) return false;
            entries[3] = WebLingoValue.FromInt64(rect.Y);
            if (!heap.TryAllocateString("width", out entries[4], out error)) return false;
            entries[5] = WebLingoValue.FromInt64(rect.Width);
            if (!heap.TryAllocateString("height", out entries[6], out error)) return false;
            entries[7] = WebLingoValue.FromInt64(rect.Height);
            return heap.TryAllocateMap(entries, 0, 4, out result, out error);
        }
        finally
        {
            heap.RemoveLastRoots(entries);
        }
    }

    private static string ReadOptString(WebLingoValue options, string key, WebLingoHeap heap, string fallback)
    {
        if (options.Kind != WebLingoValueKind.Map) return fallback;
        var count = heap.MapCount(options);
        for (var i = 0; i < count; i++)
        {
            var (entryKey, entryValue) = heap.MapEntryAt(options, i);
            if (entryKey.Kind == WebLingoValueKind.String
                && string.Equals(heap.GetString(entryKey), key, StringComparison.OrdinalIgnoreCase)
                && entryValue.Kind == WebLingoValueKind.String)
            {
                return heap.GetString(entryValue);
            }
        }
        return fallback;
    }

    private static bool ReadOptBool(WebLingoValue options, string key, WebLingoHeap heap, bool fallback)
    {
        if (options.Kind != WebLingoValueKind.Map) return fallback;
        var count = heap.MapCount(options);
        for (var i = 0; i < count; i++)
        {
            var (entryKey, entryValue) = heap.MapEntryAt(options, i);
            if (entryKey.Kind == WebLingoValueKind.String
                && string.Equals(heap.GetString(entryKey), key, StringComparison.OrdinalIgnoreCase)
                && entryValue.Kind == WebLingoValueKind.Boolean)
            {
                return entryValue.AsBoolean;
            }
        }
        return fallback;
    }

    private static MessageBoxButtons ParseButtons(string name) => name.ToLowerInvariant() switch
    {
        "okcancel" => MessageBoxButtons.OkCancel,
        "yesno" => MessageBoxButtons.YesNo,
        "yesnocancel" => MessageBoxButtons.YesNoCancel,
        "retrycancel" => MessageBoxButtons.RetryCancel,
        _ => MessageBoxButtons.Ok
    };

    private static MessageBoxIcon ParseIcon(string name) => name.ToLowerInvariant() switch
    {
        "info" or "information" => MessageBoxIcon.Information,
        "warning" => MessageBoxIcon.Warning,
        "error" => MessageBoxIcon.Error,
        "question" => MessageBoxIcon.Question,
        _ => MessageBoxIcon.None
    };

    private static WebLingoRuntimeError Invalid(string message) =>
        new(WebLingoDiagnosticCodes.InvalidOperation, message);
}
#endif
