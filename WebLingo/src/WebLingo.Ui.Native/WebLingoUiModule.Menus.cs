#if NATIVE_CSHARP
using System.Collections.Generic;
using Native.UI.Multiplatform;
using Native.UI.Multiplatform.Controls;
using Native.UI.Multiplatform.Drawing;
using WebLingo.Core;
using WebLingo.Runtime;
using UiComponent = Native.UI.Multiplatform.Component;
using UiControl = Native.UI.Multiplatform.Control;
using UiForm = Native.UI.Multiplatform.Form;

namespace WebLingo.Ui.Native;

public sealed partial class WebLingoUiModule
{
    private WebLingoNativeClass _menuItemClass = null!;
    private WebLingoNativeClass _mainMenuClass = null!;
    private WebLingoNativeClass _contextMenuClass = null!;
    private WebLingoNativeClass _toolButtonClass = null!;
    private WebLingoNativeClass _toolBarClass = null!;
    private WebLingoNativeClass _statusBarClass = null!;
    private WebLingoNativeClass _trayIconClass = null!;

    private void RegisterMenusBarsAndTray(IWebLingoNativeRegistry registry)
    {
        _menuItemClass = registry.Class("MenuItem").DeclareMadeByModule();
        _menuItemClass
            .DeclareConstructor(2, 2, ConstructMenuItem)
            .DeclareProperty("text", MenuItemGetText, MenuItemSetText)
            .DeclareProperty("shortcut", MenuItemGetShortCut, MenuItemSetShortCut)
            .DeclareProperty("enabled", MenuItemGetEnabled, MenuItemSetEnabled)
            .DeclareProperty("visible", MenuItemGetVisible, MenuItemSetVisible)
            .DeclareProperty("checked", MenuItemGetChecked, MenuItemSetChecked)
            .DeclareProperty("isSeparator", MenuItemGetIsSeparator, null)
            .DeclareProperty("itemCount", MenuItemGetItemCount, null)
            .DeclareMethod("addItem", 2, 1, MenuItemAddItem)
            .DeclareMethod("addSeparator", 0, MenuItemAddSeparator)
            .DeclareMethod("items", 0, MenuItemItems)
            .DeclareMethod("performClick", 0, MenuItemPerformClick)
            .DeclareMethod("dispose", 0, ControlDispose)
            .DeclareMethod("__subscribeClick", 1, MenuItemSubscribeClick)
            .DeclareMethod("__unsubscribeClick", 0, ClickItemUnsubscribe)
            .DeclareMethod("__nextClick", 1, ControlNextEvent)
            .DeclareWebLingoMethods(WebLingoSources.ClickItem);
        _allHandles.Add(_menuItemClass);

        _mainMenuClass = registry.Class("MainMenu").DeclareMadeByModule();
        _mainMenuClass
            .DeclareConstructor(0, ConstructMainMenu)
            .DeclareProperty("itemCount", MainMenuGetItemCount, null)
            .DeclareMethod("addItem", 1, MainMenuAddItem)
            .DeclareMethod("items", 0, MainMenuItems)
            .DeclareMethod("dispose", 0, ControlDispose);
        _allHandles.Add(_mainMenuClass);

        _contextMenuClass = registry.Class("ContextMenu").DeclareMadeByModule();
        _contextMenuClass
            .DeclareConstructor(0, ConstructContextMenu)
            .DeclareProperty("itemCount", ContextMenuGetItemCount, null)
            .DeclareMethod("addItem", 2, 1, ContextMenuAddItem)
            .DeclareMethod("addSeparator", 0, ContextMenuAddSeparator)
            .DeclareMethod("items", 0, ContextMenuItems)
            .DeclareMethod("show", 3, 2, ContextMenuShow)
            .DeclareMethod("dispose", 0, ControlDispose);
        _allHandles.Add(_contextMenuClass);

        _toolButtonClass = registry.Class("ToolButton").DeclareMadeByModule();
        _toolButtonClass
            .DeclareConstructor(2, 2, ConstructToolButton)
            .DeclareProperty("text", ToolButtonGetText, ToolButtonSetText)
            .DeclareProperty("toolTip", ToolButtonGetToolTip, ToolButtonSetToolTip)
            .DeclareProperty("enabled", ToolButtonGetEnabled, ToolButtonSetEnabled)
            .DeclareProperty("visible", ToolButtonGetVisible, ToolButtonSetVisible)
            .DeclareProperty("isToggle", ToolButtonGetIsToggle, ToolButtonSetIsToggle)
            .DeclareProperty("checked", ToolButtonGetChecked, ToolButtonSetChecked)
            .DeclareProperty("isSeparator", ToolButtonGetIsSeparator, null)
            .DeclareMethod("performClick", 0, ToolButtonPerformClick)
            .DeclareMethod("dispose", 0, ControlDispose)
            .DeclareMethod("__subscribeClick", 1, ToolButtonSubscribeClick)
            .DeclareMethod("__unsubscribeClick", 0, ClickItemUnsubscribe)
            .DeclareMethod("__nextClick", 1, ControlNextEvent)
            .DeclareWebLingoMethods(WebLingoSources.ClickItem);
        _allHandles.Add(_toolButtonClass);

        _toolBarClass = registry.Class("ToolBar").DeclareMadeByModule();
        _toolBarClass.DeclareConstructor(1, 1, (ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error) =>
            ConstructTypedControl(_toolBarClass, "ToolBar", a, heap, out result, out error));
        RegisterControlMembers(_toolBarClass);
        _toolBarClass
            .DeclareProperty("buttonCount", ToolBarGetButtonCount, null)
            .DeclareMethod("addButton", 2, 1, ToolBarAddButton)
            .DeclareMethod("addSeparator", 0, ToolBarAddSeparator)
            .DeclareMethod("buttons", 0, ToolBarButtons);
        _controlClasses["ToolBar"] = _toolBarClass;
        _allHandles.Add(_toolBarClass);

        _statusBarClass = registry.Class("StatusBar").DeclareMadeByModule();
        _statusBarClass.DeclareConstructor(1, 1, (ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error) =>
            ConstructTypedControl(_statusBarClass, "StatusBar", a, heap, out result, out error));
        RegisterControlMembers(_statusBarClass);
        _statusBarClass
            .DeclareProperty("panelCount", StatusBarGetPanelCount, null)
            .DeclareMethod("addPanel", 3, 3, StatusBarAddPanel)
            .DeclareMethod("setPanelText", 2, StatusBarSetPanelText)
            .DeclareMethod("getPanelText", 1, StatusBarGetPanelText);
        _controlClasses["StatusBar"] = _statusBarClass;
        _allHandles.Add(_statusBarClass);

        _trayIconClass = registry.Class("TrayIcon").DeclareMadeByModule();
        _trayIconClass
            .DeclareConstructor(1, 1, ConstructTrayIcon)
            .DeclareProperty("toolTip", TrayIconGetToolTip, TrayIconSetToolTip)
            .DeclareProperty("visible", TrayIconGetVisible, TrayIconSetVisible)
            .DeclareMethod("setContextMenu", 1, TrayIconSetContextMenu)
            .DeclareMethod("dispose", 0, ControlDispose)
            .DeclareMethod("__subscribeClick", 1, TrayIconSubscribeClick)
            .DeclareMethod("__unsubscribeClick", 0, ClickItemUnsubscribe)
            .DeclareMethod("__nextClick", 1, ControlNextEvent)
            .DeclareWebLingoMethods(WebLingoSources.ClickItem);
        _allHandles.Add(_trayIconClass);
    }

    private bool TryWrapNonVisualPart3(UiComponent comp, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        error = null;
        if (comp is MenuItem mi) return TryWrapComponent(_menuItemClass, mi, owns: false, heap, out result, out error);
        if (comp is MainMenu mm) return TryWrapComponent(_mainMenuClass, mm, owns: false, heap, out result, out error);
        if (comp is ContextMenu cm) return TryWrapComponent(_contextMenuClass, cm, owns: false, heap, out result, out error);
        if (comp is ToolButton tb) return TryWrapComponent(_toolButtonClass, tb, owns: false, heap, out result, out error);
        if (comp is TrayIcon ti) return TryWrapComponent(_trayIconClass, ti, owns: false, heap, out result, out error);
        return false;
    }

    private bool TryWrapComponent(WebLingoNativeClass cls, UiComponent comp, bool owns, WebLingoHeap heap,
        out WebLingoValue instance, out WebLingoRuntimeError? error)
    {
        if (!cls.TryMakeOwn(heap, out instance, out error)) return false;
        var handle = new UiHostHandle(comp, owns);
        if (cls.TrySetHostObject(instance, handle, heap, out error)) return true;
        handle.Dispose();
        return false;
    }

    // Form.setMenu / clearMenu and Control.setContextMenu
    private bool FormSetMenu(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetForm(a[0], heap, out var formHandle, out var form, out error)) return false;
        if (a[1].Kind == WebLingoValueKind.Null)
        {
            UiSession.RunOnUiThread(() => form.Menu = null);
            return true;
        }
        if (!TryGetTyped<MainMenu>(a[1], heap, "MainMenu", out var menuHandle, out var menu, out error)) return false;
        UiSession.RunOnUiThread(() => form.Menu = menu);
        formHandle.AttachChild(menuHandle);
        return true;
    }

    private bool FormClearMenu(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetForm(a[0], heap, out _, out var form, out error)) return false;
        UiSession.RunOnUiThread(() => form.Menu = null);
        return true;
    }

    private bool ControlSetContextMenu(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetControl(a[0], heap, out var ctrlHandle, out var ctrl, out error)) return false;
        if (a[1].Kind == WebLingoValueKind.Null)
        {
            UiSession.RunOnUiThread(() => ctrl.ContextMenu = null);
            return true;
        }
        if (!TryGetTyped<ContextMenu>(a[1], heap, "ContextMenu", out var menuHandle, out var menu, out error)) return false;
        UiSession.RunOnUiThread(() => ctrl.ContextMenu = menu);
        ctrlHandle.AttachChild(menuHandle);
        return true;
    }

    // MenuItem
    private bool ConstructMenuItem(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        var text = a[1].Kind == WebLingoValueKind.String ? heap.GetString(a[1]) : "";
        var shortcutText = a[2].Kind == WebLingoValueKind.String ? heap.GetString(a[2]) : "";
        var item = UiSession.RunOnUiThread(() =>
        {
            var m = new MenuItem(text, null);
            if (shortcutText.Length > 0 && KeyGesture.TryParse(shortcutText, out var g)) m.ShortCut = g;
            return m;
        });
        var handle = new UiHostHandle(item, ownsTarget: true);
        if (_menuItemClass.TrySetHostObject(a[0], handle, heap, out error)) return true;
        handle.Dispose();
        return false;
    }

    private bool MenuItemGetText(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<MenuItem>(a[0], heap, "MenuItem", out _, out var item, out error)) return false;
        return heap.TryAllocateString(UiSession.RunOnUiThread(() => item.Text ?? ""), out result, out error);
    }

    private bool MenuItemSetText(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<MenuItem>(a[0], heap, "MenuItem", out _, out var item, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.String) { error = Invalid("MenuItem.text must be a string."); return false; }
        var text = heap.GetString(a[1]);
        UiSession.RunOnUiThread(() => item.Text = text);
        return true;
    }

    private bool MenuItemGetShortCut(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<MenuItem>(a[0], heap, "MenuItem", out _, out var item, out error)) return false;
        return heap.TryAllocateString(UiSession.RunOnUiThread(() => item.ShortCut.Format()), out result, out error);
    }

    private bool MenuItemSetShortCut(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<MenuItem>(a[0], heap, "MenuItem", out _, out var item, out error)) return false;
        if (a[1].Kind == WebLingoValueKind.Null)
        {
            UiSession.RunOnUiThread(() => item.ShortCut = default);
            return true;
        }
        if (a[1].Kind != WebLingoValueKind.String) { error = Invalid("MenuItem.shortcut must be a string or null."); return false; }
        var s = heap.GetString(a[1]);
        if (s.Length == 0) { UiSession.RunOnUiThread(() => item.ShortCut = default); return true; }
        if (!KeyGesture.TryParse(s, out var gesture)) { error = Invalid($"Invalid shortcut '{s}'."); return false; }
        UiSession.RunOnUiThread(() => item.ShortCut = gesture);
        return true;
    }

    private bool MenuItemGetEnabled(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<MenuItem>(a[0], heap, "MenuItem", out _, out var item, out error)) return false;
        result = WebLingoValue.FromBoolean(UiSession.RunOnUiThread(() => item.Enabled));
        return true;
    }

    private bool MenuItemSetEnabled(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<MenuItem>(a[0], heap, "MenuItem", out _, out var item, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Boolean) { error = Invalid("MenuItem.enabled must be a Boolean."); return false; }
        var v = a[1].AsBoolean;
        UiSession.RunOnUiThread(() => item.Enabled = v);
        return true;
    }

    private bool MenuItemGetVisible(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<MenuItem>(a[0], heap, "MenuItem", out _, out var item, out error)) return false;
        result = WebLingoValue.FromBoolean(UiSession.RunOnUiThread(() => item.Visible));
        return true;
    }

    private bool MenuItemSetVisible(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<MenuItem>(a[0], heap, "MenuItem", out _, out var item, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Boolean) { error = Invalid("MenuItem.visible must be a Boolean."); return false; }
        var v = a[1].AsBoolean;
        UiSession.RunOnUiThread(() => item.Visible = v);
        return true;
    }

    private bool MenuItemGetChecked(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<MenuItem>(a[0], heap, "MenuItem", out _, out var item, out error)) return false;
        result = WebLingoValue.FromBoolean(UiSession.RunOnUiThread(() => item.Checked));
        return true;
    }

    private bool MenuItemSetChecked(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<MenuItem>(a[0], heap, "MenuItem", out _, out var item, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Boolean) { error = Invalid("MenuItem.checked must be a Boolean."); return false; }
        var v = a[1].AsBoolean;
        UiSession.RunOnUiThread(() => item.Checked = v);
        return true;
    }

    private bool MenuItemGetIsSeparator(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<MenuItem>(a[0], heap, "MenuItem", out _, out var item, out error)) return false;
        result = WebLingoValue.FromBoolean(UiSession.RunOnUiThread(() => item.IsSeparator));
        return true;
    }

    private bool MenuItemGetItemCount(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<MenuItem>(a[0], heap, "MenuItem", out _, out var item, out error)) return false;
        result = WebLingoValue.FromInt64(UiSession.RunOnUiThread(() => item.ItemCount));
        return true;
    }

    private bool MenuItemAddItem(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<MenuItem>(a[0], heap, "MenuItem", out var parentHandle, out var parent, out error)) return false;
        if (a[1].Kind == WebLingoValueKind.String)
        {
            var text = heap.GetString(a[1]);
            var shortcut = a[2].Kind == WebLingoValueKind.String ? heap.GetString(a[2]) : "";
            var child = UiSession.RunOnUiThread(() =>
            {
                var c = parent.Add(text);
                if (shortcut.Length > 0 && KeyGesture.TryParse(shortcut, out var g)) c.ShortCut = g;
                return c;
            });
            return TryWrapComponent(_menuItemClass, child, owns: false, heap, out result, out error);
        }
        if (!TryGetTyped<MenuItem>(a[1], heap, "MenuItem", out var childHandle, out var existing, out error)) return false;
        UiSession.RunOnUiThread(() => parent.Add(existing));
        parentHandle.AttachChild(childHandle);
        result = a[1];
        return true;
    }

    private bool MenuItemAddSeparator(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<MenuItem>(a[0], heap, "MenuItem", out _, out var parent, out error)) return false;
        var sep = UiSession.RunOnUiThread(() => parent.Add("-"));
        return TryWrapComponent(_menuItemClass, sep, owns: false, heap, out result, out error);
    }

    private bool MenuItemItems(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<MenuItem>(a[0], heap, "MenuItem", out _, out var parent, out error)) return false;
        var list = UiSession.RunOnUiThread(() =>
        {
            var arr = new MenuItem[parent.ItemCount];
            for (var i = 0; i < arr.Length; i++) arr[i] = parent.GetItem(i);
            return arr;
        });
        return TryWrapMenuItemArray(list, heap, out result, out error);
    }

    private bool MenuItemPerformClick(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<MenuItem>(a[0], heap, "MenuItem", out _, out var item, out error)) return false;
        UiSession.RunOnUiThread(() => item.PerformClick());
        return true;
    }

    private bool MenuItemSubscribeClick(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<MenuItem>(a[0], heap, "MenuItem", out var handle, out var item, out error)) return false;
        if (!heap.IsCallable(a[1])) { error = new WebLingoArgument("onClick", 0, 1, "the handler", "a function").Wrong(a[1], heap); return false; }
        var sub = new UiSubscription(UiSession.AllocateSubscriptionId(), "click");
        UiSession.RunOnUiThread(() =>
        {
            NotifyHandler h = _ => sub.Enqueue(new UiEventPayload("click", item.Name ?? "", "MenuItem", item.Text ?? "", boolValue: item.Checked));
            item.Click += h;
            sub.SetUnhook(() => item.Click -= h);
        });
        handle.AddSubscription(sub);
        result = WebLingoValue.FromInt64(sub.Id);
        return true;
    }

    private bool ClickItemUnsubscribe(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetHandle(a[0], heap, out var handle, out error)) return false;
        handle.Unsubscribe("click");
        return true;
    }

    // MainMenu
    private bool ConstructMainMenu(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        var menu = UiSession.RunOnUiThread(() => new MainMenu(null));
        var handle = new UiHostHandle(menu, ownsTarget: true);
        if (_mainMenuClass.TrySetHostObject(a[0], handle, heap, out error)) return true;
        handle.Dispose();
        return false;
    }

    private bool MainMenuGetItemCount(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<MainMenu>(a[0], heap, "MainMenu", out _, out var menu, out error)) return false;
        result = WebLingoValue.FromInt64(UiSession.RunOnUiThread(() => menu.ItemCount));
        return true;
    }

    private bool MainMenuAddItem(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<MainMenu>(a[0], heap, "MainMenu", out var menuHandle, out var menu, out error)) return false;
        if (a[1].Kind == WebLingoValueKind.String)
        {
            var text = heap.GetString(a[1]);
            var item = UiSession.RunOnUiThread(() => menu.Add(text));
            return TryWrapComponent(_menuItemClass, item, owns: false, heap, out result, out error);
        }
        if (!TryGetTyped<MenuItem>(a[1], heap, "MenuItem", out var itemHandle, out var existing, out error)) return false;
        UiSession.RunOnUiThread(() => menu.Add(existing));
        menuHandle.AttachChild(itemHandle);
        result = a[1];
        return true;
    }

    private bool MainMenuItems(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<MainMenu>(a[0], heap, "MainMenu", out _, out var menu, out error)) return false;
        var list = UiSession.RunOnUiThread(() =>
        {
            var arr = new MenuItem[menu.ItemCount];
            for (var i = 0; i < arr.Length; i++) arr[i] = menu.GetItem(i);
            return arr;
        });
        return TryWrapMenuItemArray(list, heap, out result, out error);
    }

    // ContextMenu
    private bool ConstructContextMenu(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        var menu = UiSession.RunOnUiThread(() => new ContextMenu(null));
        var handle = new UiHostHandle(menu, ownsTarget: true);
        if (_contextMenuClass.TrySetHostObject(a[0], handle, heap, out error)) return true;
        handle.Dispose();
        return false;
    }

    private bool ContextMenuGetItemCount(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ContextMenu>(a[0], heap, "ContextMenu", out _, out var menu, out error)) return false;
        result = WebLingoValue.FromInt64(UiSession.RunOnUiThread(() => menu.ItemCount));
        return true;
    }

    private bool ContextMenuAddItem(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ContextMenu>(a[0], heap, "ContextMenu", out var menuHandle, out var menu, out error)) return false;
        if (a[1].Kind == WebLingoValueKind.String)
        {
            var text = heap.GetString(a[1]);
            var shortcut = a[2].Kind == WebLingoValueKind.String ? heap.GetString(a[2]) : "";
            var item = UiSession.RunOnUiThread(() =>
            {
                var c = menu.Add(text);
                if (shortcut.Length > 0 && KeyGesture.TryParse(shortcut, out var g)) c.ShortCut = g;
                return c;
            });
            return TryWrapComponent(_menuItemClass, item, owns: false, heap, out result, out error);
        }
        if (!TryGetTyped<MenuItem>(a[1], heap, "MenuItem", out var itemHandle, out var existing, out error)) return false;
        UiSession.RunOnUiThread(() => menu.Add(existing));
        menuHandle.AttachChild(itemHandle);
        result = a[1];
        return true;
    }

    private bool ContextMenuAddSeparator(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ContextMenu>(a[0], heap, "ContextMenu", out _, out var menu, out error)) return false;
        var sep = UiSession.RunOnUiThread(() => menu.Add("-"));
        return TryWrapComponent(_menuItemClass, sep, owns: false, heap, out result, out error);
    }

    private bool ContextMenuItems(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ContextMenu>(a[0], heap, "ContextMenu", out _, out var menu, out error)) return false;
        var list = UiSession.RunOnUiThread(() =>
        {
            var arr = new MenuItem[menu.ItemCount];
            for (var i = 0; i < arr.Length; i++) arr[i] = menu.GetItem(i);
            return arr;
        });
        return TryWrapMenuItemArray(list, heap, out result, out error);
    }

    private bool ContextMenuShow(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ContextMenu>(a[0], heap, "ContextMenu", out _, out var menu, out error)) return false;
        if (!TryGetControl(a[1], heap, out _, out var owner, out error)) return false;
        var x = a[2].Kind == WebLingoValueKind.Int64 ? (int)a[2].AsInt64 : 0;
        var y = a[3].Kind == WebLingoValueKind.Int64 ? (int)a[3].AsInt64 : 0;
        UiSession.RunOnUiThread(() => menu.Show(owner, new Point(x, y)));
        return true;
    }

    private bool TryWrapMenuItemArray(MenuItem[] list, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        var values = new WebLingoValue[list.Length];
        heap.AddRoots(values);
        try
        {
            for (var i = 0; i < list.Length; i++)
            {
                if (!TryWrapComponent(_menuItemClass, list[i], owns: false, heap, out values[i], out error)) return false;
            }
            return heap.TryAllocateArray(values, 0, values.Length, out result, out error);
        }
        finally
        {
            heap.RemoveLastRoots(values);
        }
    }

    // ToolButton & ToolBar
    private bool ConstructToolButton(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        var text = a[1].Kind == WebLingoValueKind.String ? heap.GetString(a[1]) : "";
        var tip = a[2].Kind == WebLingoValueKind.String ? heap.GetString(a[2]) : "";
        var btn = UiSession.RunOnUiThread(() => new ToolButton(text, null) { ToolTip = tip });
        var handle = new UiHostHandle(btn, ownsTarget: true);
        if (_toolButtonClass.TrySetHostObject(a[0], handle, heap, out error)) return true;
        handle.Dispose();
        return false;
    }

    private bool ToolButtonGetText(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ToolButton>(a[0], heap, "ToolButton", out _, out var btn, out error)) return false;
        return heap.TryAllocateString(UiSession.RunOnUiThread(() => btn.Text ?? ""), out result, out error);
    }

    private bool ToolButtonSetText(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ToolButton>(a[0], heap, "ToolButton", out _, out var btn, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.String) { error = Invalid("ToolButton.text must be a string."); return false; }
        var v = heap.GetString(a[1]);
        UiSession.RunOnUiThread(() => btn.Text = v);
        return true;
    }

    private bool ToolButtonGetToolTip(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ToolButton>(a[0], heap, "ToolButton", out _, out var btn, out error)) return false;
        return heap.TryAllocateString(UiSession.RunOnUiThread(() => btn.ToolTip ?? ""), out result, out error);
    }

    private bool ToolButtonSetToolTip(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ToolButton>(a[0], heap, "ToolButton", out _, out var btn, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.String) { error = Invalid("ToolButton.toolTip must be a string."); return false; }
        var v = heap.GetString(a[1]);
        UiSession.RunOnUiThread(() => btn.ToolTip = v);
        return true;
    }

    private bool ToolButtonGetEnabled(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ToolButton>(a[0], heap, "ToolButton", out _, out var btn, out error)) return false;
        result = WebLingoValue.FromBoolean(UiSession.RunOnUiThread(() => btn.Enabled));
        return true;
    }

    private bool ToolButtonSetEnabled(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ToolButton>(a[0], heap, "ToolButton", out _, out var btn, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Boolean) { error = Invalid("ToolButton.enabled must be a Boolean."); return false; }
        var v = a[1].AsBoolean;
        UiSession.RunOnUiThread(() => btn.Enabled = v);
        return true;
    }

    private bool ToolButtonGetVisible(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ToolButton>(a[0], heap, "ToolButton", out _, out var btn, out error)) return false;
        result = WebLingoValue.FromBoolean(UiSession.RunOnUiThread(() => btn.Visible));
        return true;
    }

    private bool ToolButtonSetVisible(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ToolButton>(a[0], heap, "ToolButton", out _, out var btn, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Boolean) { error = Invalid("ToolButton.visible must be a Boolean."); return false; }
        var v = a[1].AsBoolean;
        UiSession.RunOnUiThread(() => btn.Visible = v);
        return true;
    }

    private bool ToolButtonGetIsToggle(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ToolButton>(a[0], heap, "ToolButton", out _, out var btn, out error)) return false;
        result = WebLingoValue.FromBoolean(UiSession.RunOnUiThread(() => btn.IsToggle));
        return true;
    }

    private bool ToolButtonSetIsToggle(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ToolButton>(a[0], heap, "ToolButton", out _, out var btn, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Boolean) { error = Invalid("ToolButton.isToggle must be a Boolean."); return false; }
        var v = a[1].AsBoolean;
        UiSession.RunOnUiThread(() => btn.IsToggle = v);
        return true;
    }

    private bool ToolButtonGetChecked(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ToolButton>(a[0], heap, "ToolButton", out _, out var btn, out error)) return false;
        result = WebLingoValue.FromBoolean(UiSession.RunOnUiThread(() => btn.Checked));
        return true;
    }

    private bool ToolButtonSetChecked(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ToolButton>(a[0], heap, "ToolButton", out _, out var btn, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Boolean) { error = Invalid("ToolButton.checked must be a Boolean."); return false; }
        var v = a[1].AsBoolean;
        UiSession.RunOnUiThread(() => btn.Checked = v);
        return true;
    }

    private bool ToolButtonGetIsSeparator(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ToolButton>(a[0], heap, "ToolButton", out _, out var btn, out error)) return false;
        result = WebLingoValue.FromBoolean(UiSession.RunOnUiThread(() => btn.IsSeparator));
        return true;
    }

    private bool ToolButtonPerformClick(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ToolButton>(a[0], heap, "ToolButton", out _, out var btn, out error)) return false;
        UiSession.RunOnUiThread(() => btn.PerformClick());
        return true;
    }

    private bool ToolButtonSubscribeClick(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ToolButton>(a[0], heap, "ToolButton", out var handle, out var btn, out error)) return false;
        if (!heap.IsCallable(a[1])) { error = new WebLingoArgument("onClick", 0, 1, "the handler", "a function").Wrong(a[1], heap); return false; }
        var sub = new UiSubscription(UiSession.AllocateSubscriptionId(), "click");
        UiSession.RunOnUiThread(() =>
        {
            NotifyHandler h = _ => sub.Enqueue(new UiEventPayload("click", btn.Name ?? "", "ToolButton", btn.Text ?? "", boolValue: btn.Checked));
            btn.Click += h;
            sub.SetUnhook(() => btn.Click -= h);
        });
        handle.AddSubscription(sub);
        result = WebLingoValue.FromInt64(sub.Id);
        return true;
    }

    private bool ToolBarGetButtonCount(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ToolBar>(a[0], heap, "ToolBar", out _, out var bar, out error)) return false;
        result = WebLingoValue.FromInt64(UiSession.RunOnUiThread(() => bar.ButtonCount));
        return true;
    }

    private bool ToolBarAddButton(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ToolBar>(a[0], heap, "ToolBar", out var barHandle, out var bar, out error)) return false;
        if (a[1].Kind == WebLingoValueKind.String)
        {
            var text = heap.GetString(a[1]);
            var tip = a[2].Kind == WebLingoValueKind.String ? heap.GetString(a[2]) : "";
            var btn = UiSession.RunOnUiThread(() =>
            {
                var b = bar.AddButton(text);
                if (tip.Length > 0) b.ToolTip = tip;
                return b;
            });
            return TryWrapComponent(_toolButtonClass, btn, owns: false, heap, out result, out error);
        }
        if (!TryGetTyped<ToolButton>(a[1], heap, "ToolButton", out var btnHandle, out var existing, out error)) return false;
        UiSession.RunOnUiThread(() => bar.AddButton(existing));
        barHandle.AttachChild(btnHandle);
        result = a[1];
        return true;
    }

    private bool ToolBarAddSeparator(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ToolBar>(a[0], heap, "ToolBar", out _, out var bar, out error)) return false;
        var sep = UiSession.RunOnUiThread(() => bar.AddSeparator());
        return TryWrapComponent(_toolButtonClass, sep, owns: false, heap, out result, out error);
    }

    private bool ToolBarButtons(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ToolBar>(a[0], heap, "ToolBar", out _, out var bar, out error)) return false;
        var list = UiSession.RunOnUiThread(() =>
        {
            var arr = new ToolButton[bar.ButtonCount];
            for (var i = 0; i < arr.Length; i++) arr[i] = bar.GetButton(i);
            return arr;
        });
        var values = new WebLingoValue[list.Length];
        heap.AddRoots(values);
        try
        {
            for (var i = 0; i < list.Length; i++)
            {
                if (!TryWrapComponent(_toolButtonClass, list[i], owns: false, heap, out values[i], out error)) return false;
            }
            return heap.TryAllocateArray(values, 0, values.Length, out result, out error);
        }
        finally
        {
            heap.RemoveLastRoots(values);
        }
    }

    // StatusBar
    private bool StatusBarGetPanelCount(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<StatusBar>(a[0], heap, "StatusBar", out _, out var bar, out error)) return false;
        result = WebLingoValue.FromInt64(UiSession.RunOnUiThread(() => bar.PanelCount));
        return true;
    }

    private bool StatusBarAddPanel(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<StatusBar>(a[0], heap, "StatusBar", out _, out var bar, out error)) return false;
        var text = a[1].Kind == WebLingoValueKind.String ? heap.GetString(a[1]) : "";
        var width = a[2].Kind == WebLingoValueKind.Int64 ? (int)Math.Max(16, a[2].AsInt64) : 120;
        var spring = a[3].Kind == WebLingoValueKind.Boolean && a[3].AsBoolean;
        var idx = UiSession.RunOnUiThread(() =>
        {
            var index = bar.PanelCount;
            bar.AddPanel(text, width, spring);
            return index;
        });
        result = WebLingoValue.FromInt64(idx);
        return true;
    }

    private bool StatusBarSetPanelText(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<StatusBar>(a[0], heap, "StatusBar", out _, out var bar, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Int64) { error = Invalid("Panel index must be an integer."); return false; }
        if (a[2].Kind != WebLingoValueKind.String) { error = Invalid("Panel text must be a string."); return false; }
        var idx = (int)a[1].AsInt64;
        var text = heap.GetString(a[2]);
        UiSession.RunOnUiThread(() => bar.SetPanelText(idx, text));
        return true;
    }

    private bool StatusBarGetPanelText(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<StatusBar>(a[0], heap, "StatusBar", out _, out var bar, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Int64) { error = Invalid("Panel index must be an integer."); return false; }
        var idx = (int)a[1].AsInt64;
        var text = UiSession.RunOnUiThread(() => idx >= 0 && idx < bar.PanelCount ? bar.GetPanel(idx).Text : "");
        return heap.TryAllocateString(text ?? "", out result, out error);
    }

    // TrayIcon
    private bool ConstructTrayIcon(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        var tip = ReadOptString(a[1], "toolTip", heap, "");
        var vis = ReadOptBool(a[1], "visible", heap, false);
        var tray = UiSession.RunOnUiThread(() => new TrayIcon(null) { ToolTip = tip, Visible = vis });
        var handle = new UiHostHandle(tray, ownsTarget: true);
        if (_trayIconClass.TrySetHostObject(a[0], handle, heap, out error)) return true;
        handle.Dispose();
        return false;
    }

    private bool TrayIconGetToolTip(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<TrayIcon>(a[0], heap, "TrayIcon", out _, out var tray, out error)) return false;
        return heap.TryAllocateString(UiSession.RunOnUiThread(() => tray.ToolTip ?? ""), out result, out error);
    }

    private bool TrayIconSetToolTip(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<TrayIcon>(a[0], heap, "TrayIcon", out _, out var tray, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.String) { error = Invalid("TrayIcon.toolTip must be a string."); return false; }
        var v = heap.GetString(a[1]);
        UiSession.RunOnUiThread(() => tray.ToolTip = v);
        return true;
    }

    private bool TrayIconGetVisible(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<TrayIcon>(a[0], heap, "TrayIcon", out _, out var tray, out error)) return false;
        result = WebLingoValue.FromBoolean(UiSession.RunOnUiThread(() => tray.Visible));
        return true;
    }

    private bool TrayIconSetVisible(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<TrayIcon>(a[0], heap, "TrayIcon", out _, out var tray, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Boolean) { error = Invalid("TrayIcon.visible must be a Boolean."); return false; }
        var v = a[1].AsBoolean;
        UiSession.RunOnUiThread(() => tray.Visible = v);
        return true;
    }

    private bool TrayIconSetContextMenu(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<TrayIcon>(a[0], heap, "TrayIcon", out var trayHandle, out var tray, out error)) return false;
        if (a[1].Kind == WebLingoValueKind.Null)
        {
            UiSession.RunOnUiThread(() => tray.ContextMenu = null);
            return true;
        }
        if (!TryGetTyped<ContextMenu>(a[1], heap, "ContextMenu", out var menuHandle, out var menu, out error)) return false;
        UiSession.RunOnUiThread(() => tray.ContextMenu = menu);
        trayHandle.AttachChild(menuHandle);
        return true;
    }

    private bool TrayIconSubscribeClick(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<TrayIcon>(a[0], heap, "TrayIcon", out var handle, out var tray, out error)) return false;
        if (!heap.IsCallable(a[1])) { error = new WebLingoArgument("onClick", 0, 1, "the handler", "a function").Wrong(a[1], heap); return false; }
        var sub = new UiSubscription(UiSession.AllocateSubscriptionId(), "click");
        UiSession.RunOnUiThread(() =>
        {
            NotifyHandler h = _ => sub.Enqueue(new UiEventPayload("click", tray.Name ?? "", "TrayIcon", tray.ToolTip ?? ""));
            tray.Click += h;
            sub.SetUnhook(() => tray.Click -= h);
        });
        handle.AddSubscription(sub);
        result = WebLingoValue.FromInt64(sub.Id);
        return true;
    }
}
#endif
