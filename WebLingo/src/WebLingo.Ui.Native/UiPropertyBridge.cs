#if NATIVE_CSHARP
using System.Globalization;
using Native.UI.Multiplatform;
using Native.UI.Multiplatform.Controls;
using Native.UI.Multiplatform.Design;
using Native.UI.Multiplatform.Drawing;
using WebLingo.Core;
using WebLingo.Runtime;
using UiColor = Native.UI.Multiplatform.Drawing.Color;
using UiControl = Native.UI.Multiplatform.Control;
using UiForm = Native.UI.Multiplatform.Form;

namespace WebLingo.Ui.Native;

internal static class UiPropertyBridge
{
    public static bool TryApplyMap(UiControl control, WebLingoValue mapValue, WebLingoHeap heap, out WebLingoRuntimeError? error)
    {
        error = null;
        if (mapValue.Kind == WebLingoValueKind.Null) return true;
        if (mapValue.Kind != WebLingoValueKind.Map)
        {
            error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation, "Control options must be a map of property names to values.");
            return false;
        }
        var count = heap.MapCount(mapValue);
        for (var i = 0; i < count; i++)
        {
            var (entryKey, entryValue) = heap.MapEntryAt(mapValue, i);
            if (entryKey.Kind != WebLingoValueKind.String)
            {
                error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation, "Control option keys must be strings.");
                return false;
            }
            var key = heap.GetString(entryKey);
            if (!TrySet(control, key, entryValue, heap, out error)) return false;
        }
        return true;
    }

    public static bool TryGet(UiControl control, string name, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        error = null;
        var key = name.ToLowerInvariant();
        switch (key)
        {
            case "type":
                return heap.TryAllocateString(ControlPropertyInspector.GetControlTypeName(control), out result, out error);
            case "name":
                return heap.TryAllocateString(control.Name ?? "", out result, out error);
            case "text":
                return heap.TryAllocateString(control.Text ?? "", out result, out error);
            case "title":
                if (control is Card cardTitle) return heap.TryAllocateString(cardTitle.Title ?? "", out result, out error);
                if (control is UiForm) return heap.TryAllocateString(control.Text ?? "", out result, out error);
                break;
            case "visible":
                result = WebLingoValue.FromBoolean(control.Visible);
                return true;
            case "enabled":
                result = WebLingoValue.FromBoolean(control.Enabled);
                return true;
            case "left":
                result = WebLingoValue.FromInt64(control.Left);
                return true;
            case "top":
                result = WebLingoValue.FromInt64(control.Top);
                return true;
            case "width":
                result = WebLingoValue.FromInt64(control is UiForm fw ? fw.ClientSize.Width : control.Width);
                return true;
            case "height":
                result = WebLingoValue.FromInt64(control is UiForm fh ? fh.ClientSize.Height : control.Height);
                return true;
            case "dock":
                return heap.TryAllocateString(control.Dock.ToString().ToLowerInvariant(), out result, out error);
            case "anchor":
                return heap.TryAllocateString(NuiformMarkup.FormatAnchor(control.Anchor), out result, out error);
            case "tooltip":
            case "tooltiptext":
                return heap.TryAllocateString(control.ToolTipText ?? "", out result, out error);
            case "taborder":
                result = WebLingoValue.FromInt64(control.TabOrder);
                return true;
            case "tabstop":
                result = WebLingoValue.FromBoolean(control.TabStop);
                return true;
            case "gridrow":
                result = WebLingoValue.FromInt64(control.GridRow);
                return true;
            case "gridcolumn":
                result = WebLingoValue.FromInt64(control.GridColumn);
                return true;
            case "rowspan":
                result = WebLingoValue.FromInt64(control.RowSpan);
                return true;
            case "colspan":
                result = WebLingoValue.FromInt64(control.ColSpan);
                return true;
            case "checked":
                if (control is CheckBox chk) { result = WebLingoValue.FromBoolean(chk.Checked); return true; }
                if (control is RadioButton rad) { result = WebLingoValue.FromBoolean(rad.Checked); return true; }
                break;
            case "isdefault":
                if (control is Button btn) { result = WebLingoValue.FromBoolean(btn.IsDefault); return true; }
                break;
            case "readonly":
                if (control is TextBox tbRo) { result = WebLingoValue.FromBoolean(tbRo.ReadOnly); return true; }
                break;
            case "multiline":
                if (control is TextBox tbMl) { result = WebLingoValue.FromBoolean(tbMl.Multiline); return true; }
                break;
            case "placeholder":
            case "placeholdertext":
                if (control is TextBox tbPh) return heap.TryAllocateString(tbPh.PlaceholderText ?? "", out result, out error);
                break;
            case "minimum":
                if (control is ProgressBar pbMin) { result = WebLingoValue.FromInt64(pbMin.Minimum); return true; }
                if (control is NumericUpDown nMin) { result = WebLingoValue.FromInt64(nMin.Minimum); return true; }
                if (control is TrackBar tMin) { result = WebLingoValue.FromInt64(tMin.Minimum); return true; }
                break;
            case "maximum":
                if (control is ProgressBar pbMax) { result = WebLingoValue.FromInt64(pbMax.Maximum); return true; }
                if (control is NumericUpDown nMax) { result = WebLingoValue.FromInt64(nMax.Maximum); return true; }
                if (control is TrackBar tMax) { result = WebLingoValue.FromInt64(tMax.Maximum); return true; }
                break;
            case "value":
                if (control is ProgressBar pbVal) { result = WebLingoValue.FromInt64(pbVal.Value); return true; }
                if (control is NumericUpDown nVal) { result = WebLingoValue.FromInt64(nVal.Value); return true; }
                if (control is TrackBar tVal) { result = WebLingoValue.FromInt64(tVal.Value); return true; }
                break;
            case "spacing":
                if (control is StackPanel sp) { result = WebLingoValue.FromInt64(sp.Spacing); return true; }
                break;
            case "orientation":
                if (control is StackPanel spO) return heap.TryAllocateString(spO.Orientation.ToString().ToLowerInvariant(), out result, out error);
                if (control is WrapPanel wpO) return heap.TryAllocateString(wpO.Orientation.ToString().ToLowerInvariant(), out result, out error);
                break;
            case "selectedindex":
                if (control is ListBox lb) { result = WebLingoValue.FromInt64(lb.SelectedIndex); return true; }
                if (control is ComboBox cb) { result = WebLingoValue.FromInt64(cb.SelectedIndex); return true; }
                break;
            case "selecteditem":
                if (control is ListBox lbSel)
                {
                    if (lbSel.SelectedIndex < 0 || lbSel.SelectedIndex >= lbSel.ItemCount) { result = WebLingoValue.Null; return true; }
                    return heap.TryAllocateString(lbSel.GetItem(lbSel.SelectedIndex), out result, out error);
                }
                if (control is ComboBox cbSel)
                {
                    if (cbSel.SelectedIndex < 0 || cbSel.SelectedIndex >= cbSel.ItemCount) { result = WebLingoValue.Null; return true; }
                    return heap.TryAllocateString(cbSel.GetItem(cbSel.SelectedIndex), out result, out error);
                }
                break;
            case "items":
                if (control is ListBox lbItems) return TryGetItemsArray(lbItems.ItemCount, i => lbItems.GetItem(i), heap, out result, out error);
                if (control is ComboBox cbItems) return TryGetItemsArray(cbItems.ItemCount, i => cbItems.GetItem(i), heap, out result, out error);
                break;
            case "resizable":
                if (control is UiForm fRes) { result = WebLingoValue.FromBoolean(fRes.Resizable); return true; }
                break;
            case "topmost":
                if (control is UiForm fTop) { result = WebLingoValue.FromBoolean(fTop.TopMost); return true; }
                break;
            case "showintaskbar":
                if (control is UiForm fTask) { result = WebLingoValue.FromBoolean(fTask.ShowInTaskbar); return true; }
                break;
            case "acceptfiles":
                if (control is UiForm fDrop) { result = WebLingoValue.FromBoolean(fDrop.AcceptFiles); return true; }
                break;
            case "startposition":
                if (control is UiForm fPos) return heap.TryAllocateString(fPos.StartPosition.ToString(), out result, out error);
                break;
            case "windowstate":
                if (control is UiForm fWs) return heap.TryAllocateString(fWs.WindowState.ToString().ToLowerInvariant(), out result, out error);
                break;
            case "dialogresult":
                if (control is UiForm fDr) return heap.TryAllocateString(fDr.DialogResult.ToString().ToLowerInvariant(), out result, out error);
                break;
        }

        // Fallback to ControlPropertyInspector across all 60 Native.UI.Multiplatform controls.
        var props = ControlPropertyInspector.GetProperties(control);
        for (var i = 0; i < props.Length; i++)
        {
            if (string.Equals(props[i].Name, name, StringComparison.OrdinalIgnoreCase))
                return ConvertInspectorValue(props[i], heap, out result, out error);
        }
        error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation,
            $"Control '{ControlPropertyInspector.GetControlTypeName(control)}' has no property '{name}'.");
        return false;
    }

    public static bool TrySet(UiControl control, string name, WebLingoValue value, WebLingoHeap heap, out WebLingoRuntimeError? error)
    {
        error = null;
        var key = name.ToLowerInvariant();
        switch (key)
        {
            case "name":
                if (!TryAsString(value, heap, out var n)) return Wrong(name, "a string", value, heap, out error);
                control.Name = n;
                return true;
            case "text":
                if (!TryAsString(value, heap, out var t)) return Wrong(name, "a string", value, heap, out error);
                control.Text = t;
                return true;
            case "title":
                if (!TryAsString(value, heap, out var ttl)) return Wrong(name, "a string", value, heap, out error);
                if (control is Card cardTitle) { cardTitle.Title = ttl; return true; }
                if (control is UiForm) { control.Text = ttl; return true; }
                break;
            case "visible":
                if (!TryAsBool(value, out var vis)) return Wrong(name, "a Boolean", value, heap, out error);
                control.Visible = vis;
                return true;
            case "enabled":
                if (!TryAsBool(value, out var en)) return Wrong(name, "a Boolean", value, heap, out error);
                control.Enabled = en;
                return true;
            case "left":
                if (!TryAsInt(value, out var lx)) return Wrong(name, "an integer", value, heap, out error);
                control.Left = lx;
                return true;
            case "top":
                if (!TryAsInt(value, out var ty)) return Wrong(name, "an integer", value, heap, out error);
                control.Top = ty;
                return true;
            case "width":
                if (!TryAsInt(value, out var w) || w < 0) return Wrong(name, "a non-negative integer", value, heap, out error);
                if (control is UiForm fw) fw.ClientSize = new Size(Math.Max(1, w), fw.ClientSize.Height);
                else control.Width = w;
                return true;
            case "height":
                if (!TryAsInt(value, out var h) || h < 0) return Wrong(name, "a non-negative integer", value, heap, out error);
                if (control is UiForm fh) fh.ClientSize = new Size(fh.ClientSize.Width, Math.Max(1, h));
                else control.Height = h;
                return true;
            case "dock":
                if (!TryAsString(value, heap, out var ds) || !ControlPropertyInspector.TryParseDock(ds, out var dock))
                    return Wrong(name, "a dock edge (\"none\", \"top\", \"bottom\", \"left\", \"right\", \"fill\")", value, heap, out error);
                control.Dock = dock;
                return true;
            case "anchor":
                if (!TryAsString(value, heap, out var ancStr) || !NuiformMarkup.TryParseAnchor(ancStr, out var anc))
                    return Wrong(name, "an anchor string (e.g. \"Top,Left\")", value, heap, out error);
                control.Anchor = anc;
                return true;
            case "padding":
                if (TryAsPadding(value, heap, out var pad)) { control.Padding = pad; return true; }
                return Wrong(name, "an integer or \"L,T,R,B\" padding string", value, heap, out error);
            case "margins":
                if (TryAsPadding(value, heap, out var marg)) { control.Margins = marg; return true; }
                return Wrong(name, "an integer or \"L,T,R,B\" margin string", value, heap, out error);
            case "backcolor":
                if (!TryAsString(value, heap, out var bgStr) || !UiColor.TryParse(bgStr, out var bg))
                    return Wrong(name, "a color string (e.g. \"#RRGGBB\")", value, heap, out error);
                control.BackColor = bg;
                return true;
            case "forecolor":
                if (!TryAsString(value, heap, out var fgStr) || !UiColor.TryParse(fgStr, out var fg))
                    return Wrong(name, "a color string (e.g. \"#RRGGBB\")", value, heap, out error);
                control.ForeColor = fg;
                return true;
            case "tooltip":
            case "tooltiptext":
                if (!TryAsString(value, heap, out var tip)) return Wrong(name, "a string", value, heap, out error);
                control.ToolTipText = tip;
                return true;
            case "taborder":
                if (!TryAsInt(value, out var to)) return Wrong(name, "an integer", value, heap, out error);
                control.TabOrder = to;
                return true;
            case "tabstop":
                if (!TryAsBool(value, out var ts)) return Wrong(name, "a Boolean", value, heap, out error);
                control.TabStop = ts;
                return true;
            case "gridrow":
                if (!TryAsInt(value, out var gr) || gr < 0) return Wrong(name, "a non-negative integer", value, heap, out error);
                control.GridRow = gr;
                return true;
            case "gridcolumn":
                if (!TryAsInt(value, out var gc) || gc < 0) return Wrong(name, "a non-negative integer", value, heap, out error);
                control.GridColumn = gc;
                return true;
            case "rowspan":
                if (!TryAsInt(value, out var rs) || rs < 1) return Wrong(name, "a positive integer", value, heap, out error);
                control.RowSpan = rs;
                return true;
            case "colspan":
                if (!TryAsInt(value, out var cs) || cs < 1) return Wrong(name, "a positive integer", value, heap, out error);
                control.ColSpan = cs;
                return true;
            case "checked":
                if (!TryAsBool(value, out var ch)) return Wrong(name, "a Boolean", value, heap, out error);
                if (control is CheckBox chk) { chk.Checked = ch; return true; }
                if (control is RadioButton rad) { rad.Checked = ch; return true; }
                break;
            case "isdefault":
                if (!TryAsBool(value, out var isDef)) return Wrong(name, "a Boolean", value, heap, out error);
                if (control is Button btn) { btn.IsDefault = isDef; return true; }
                break;
            case "readonly":
                if (!TryAsBool(value, out var ro)) return Wrong(name, "a Boolean", value, heap, out error);
                if (control is TextBox tbRo) { tbRo.ReadOnly = ro; return true; }
                break;
            case "multiline":
                if (!TryAsBool(value, out var ml)) return Wrong(name, "a Boolean", value, heap, out error);
                if (control is TextBox tbMl) { tbMl.Multiline = ml; return true; }
                break;
            case "placeholder":
            case "placeholdertext":
                if (!TryAsString(value, heap, out var ph)) return Wrong(name, "a string", value, heap, out error);
                if (control is TextBox tbPh) { tbPh.PlaceholderText = ph; return true; }
                break;
            case "minimum":
                if (!TryAsInt(value, out var min)) return Wrong(name, "an integer", value, heap, out error);
                if (control is ProgressBar pbMin) { pbMin.Minimum = min; return true; }
                if (control is NumericUpDown nMin) { nMin.Minimum = min; return true; }
                if (control is TrackBar tMin) { tMin.Minimum = min; return true; }
                break;
            case "maximum":
                if (!TryAsInt(value, out var max)) return Wrong(name, "an integer", value, heap, out error);
                if (control is ProgressBar pbMax) { pbMax.Maximum = max; return true; }
                if (control is NumericUpDown nMax) { nMax.Maximum = max; return true; }
                if (control is TrackBar tMax) { tMax.Maximum = max; return true; }
                break;
            case "value":
                if (!TryAsInt(value, out var iv)) return Wrong(name, "an integer", value, heap, out error);
                if (control is ProgressBar pbVal) { pbVal.Value = iv; return true; }
                if (control is NumericUpDown nVal) { nVal.Value = iv; return true; }
                if (control is TrackBar tVal) { tVal.Value = iv; return true; }
                break;
            case "spacing":
                if (!TryAsInt(value, out var spVal) || spVal < 0) return Wrong(name, "a non-negative integer", value, heap, out error);
                if (control is StackPanel sp) { sp.Spacing = spVal; return true; }
                break;
            case "orientation":
                if (!TryAsString(value, heap, out var oriStr) || !TryParseOrientation(oriStr, out var ori))
                    return Wrong(name, "\"vertical\" or \"horizontal\"", value, heap, out error);
                if (control is StackPanel spO) { spO.Orientation = ori; return true; }
                if (control is WrapPanel wpO) { wpO.Orientation = ori; return true; }
                break;
            case "selectedindex":
                if (!TryAsInt(value, out var idx)) return Wrong(name, "an integer", value, heap, out error);
                if (control is ListBox lb) { lb.SelectedIndex = idx; return true; }
                if (control is ComboBox cb) { cb.SelectedIndex = idx; return true; }
                break;
            case "items":
                if (value.Kind != WebLingoValueKind.Array) return Wrong(name, "an array of strings", value, heap, out error);
                var arr = heap.GetArray(value);
                if (control is ListBox lbItems)
                {
                    lbItems.ClearItems();
                    for (var i = 0; i < arr.Count; i++)
                    {
                        if (!TryAsString(arr[i], heap, out var item)) return Wrong("items", "an array of strings", arr[i], heap, out error);
                        lbItems.AddItem(item);
                    }
                    return true;
                }
                if (control is ComboBox cbItems)
                {
                    cbItems.ClearItems();
                    for (var i = 0; i < arr.Count; i++)
                    {
                        if (!TryAsString(arr[i], heap, out var item)) return Wrong("items", "an array of strings", arr[i], heap, out error);
                        cbItems.AddItem(item);
                    }
                    return true;
                }
                break;
            case "resizable":
                if (!TryAsBool(value, out var res)) return Wrong(name, "a Boolean", value, heap, out error);
                if (control is UiForm fRes) { fRes.Resizable = res; return true; }
                break;
            case "topmost":
                if (!TryAsBool(value, out var top)) return Wrong(name, "a Boolean", value, heap, out error);
                if (control is UiForm fTop) { fTop.TopMost = top; return true; }
                break;
            case "showintaskbar":
                if (!TryAsBool(value, out var sit)) return Wrong(name, "a Boolean", value, heap, out error);
                if (control is UiForm fTask) { fTask.ShowInTaskbar = sit; return true; }
                break;
            case "acceptfiles":
                if (!TryAsBool(value, out var af)) return Wrong(name, "a Boolean", value, heap, out error);
                if (control is UiForm fDrop) { fDrop.AcceptFiles = af; return true; }
                break;
            case "startposition":
                if (!TryAsString(value, heap, out var posStr) || !TryParseStartPosition(posStr, out var pos))
                    return Wrong(name, "\"centerScreen\", \"manual\", or \"defaultLocation\"", value, heap, out error);
                if (control is UiForm fPos) { fPos.StartPosition = pos; return true; }
                break;
            case "windowstate":
                if (!TryAsString(value, heap, out var wsStr) || !TryParseWindowState(wsStr, out var ws))
                    return Wrong(name, "\"normal\", \"minimized\", or \"maximized\"", value, heap, out error);
                if (control is UiForm fWs) { fWs.WindowState = ws; return true; }
                break;
            case "dialogresult":
                if (!TryAsString(value, heap, out var drStr) || !TryParseDialogResult(drStr, out var dr))
                    return Wrong(name, "a dialog result (\"none\", \"ok\", \"cancel\", \"yes\", \"no\")", value, heap, out error);
                if (control is UiForm fDr) { fDr.DialogResult = dr; return true; }
                break;
        }

        // Fallback to ControlPropertyInspector.SetProperty (matching property name case-insensitively).
        var props = ControlPropertyInspector.GetProperties(control);
        for (var i = 0; i < props.Length; i++)
        {
            if (string.Equals(props[i].Name, name, StringComparison.OrdinalIgnoreCase))
            {
                if (props[i].ReadOnly)
                {
                    error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation, $"Property '{props[i].Name}' is read-only.");
                    return false;
                }
                var text = ToInspectorString(value, heap);
                if (ControlPropertyInspector.SetProperty(control, props[i].Name, text)) return true;
                error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation,
                    $"Invalid value '{text}' for property '{props[i].Name}'.");
                return false;
            }
        }
        error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation,
            $"Control '{ControlPropertyInspector.GetControlTypeName(control)}' has no writable property '{name}'.");
        return false;
    }

    public static bool TryGetPropertiesMap(UiControl control, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        var props = ControlPropertyInspector.GetProperties(control);
        var entries = new WebLingoValue[props.Length * 2];
        heap.AddRoots(entries);
        try
        {
            for (var i = 0; i < props.Length; i++)
            {
                if (!heap.TryAllocateString(props[i].Name, out entries[2 * i], out error)) return false;
                if (!ConvertInspectorValue(props[i], heap, out entries[2 * i + 1], out error)) return false;
            }
            return heap.TryAllocateMap(entries, 0, props.Length, out result, out error);
        }
        finally
        {
            heap.RemoveLastRoots(entries);
        }
    }

    private static bool TryGetItemsArray(int count, Func<int, string> getItem, WebLingoHeap heap,
        out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        var items = new WebLingoValue[count];
        heap.AddRoots(items);
        try
        {
            for (var i = 0; i < count; i++)
            {
                if (!heap.TryAllocateString(getItem(i), out items[i], out error)) return false;
            }
            return heap.TryAllocateArray(items, 0, count, out result, out error);
        }
        finally
        {
            heap.RemoveLastRoots(items);
        }
    }

    private static bool ConvertInspectorValue(PropertyEntry entry, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        error = null;
        if (entry.EditorKind == PropertyEditorKind.Bool)
        {
            result = WebLingoValue.FromBoolean(string.Equals(entry.Value, "True", StringComparison.OrdinalIgnoreCase));
            return true;
        }
        if (entry.EditorKind == PropertyEditorKind.Int && int.TryParse(entry.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var iv))
        {
            result = WebLingoValue.FromInt64(iv);
            return true;
        }
        if (entry.EditorKind == PropertyEditorKind.Float && double.TryParse(entry.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var dv))
        {
            result = WebLingoValue.FromBinary64(dv);
            return true;
        }
        return heap.TryAllocateString(entry.Value ?? "", out result, out error);
    }

    private static string ToInspectorString(WebLingoValue value, WebLingoHeap heap) => value.Kind switch
    {
        WebLingoValueKind.String => heap.GetString(value),
        WebLingoValueKind.Boolean => value.AsBoolean ? "True" : "False",
        WebLingoValueKind.Int64 => value.AsInt64.ToString(CultureInfo.InvariantCulture),
        WebLingoValueKind.Binary64 => value.AsBinary64.ToString(CultureInfo.InvariantCulture),
        _ => ""
    };

    private static bool TryAsString(WebLingoValue value, WebLingoHeap heap, out string text)
    {
        if (value.Kind == WebLingoValueKind.String) { text = heap.GetString(value); return true; }
        text = "";
        return false;
    }

    private static bool TryAsBool(WebLingoValue value, out bool result)
    {
        if (value.Kind == WebLingoValueKind.Boolean) { result = value.AsBoolean; return true; }
        result = false;
        return false;
    }

    private static bool TryAsInt(WebLingoValue value, out int result)
    {
        if (value.Kind == WebLingoValueKind.Int64 && value.AsInt64 is >= int.MinValue and <= int.MaxValue)
        {
            result = (int)value.AsInt64;
            return true;
        }
        result = 0;
        return false;
    }

    private static bool TryAsPadding(WebLingoValue value, WebLingoHeap heap, out Padding pad)
    {
        if (TryAsInt(value, out var all) && all >= 0) { pad = new Padding(all); return true; }
        if (TryAsString(value, heap, out var text) && NuiformMarkup.TryParsePadding(text, out pad)) return true;
        pad = Padding.Empty;
        return false;
    }

    private static bool TryParseOrientation(string text, out Orientation orientation)
    {
        if (string.Equals(text, "vertical", StringComparison.OrdinalIgnoreCase)) { orientation = Orientation.Vertical; return true; }
        if (string.Equals(text, "horizontal", StringComparison.OrdinalIgnoreCase)) { orientation = Orientation.Horizontal; return true; }
        orientation = Orientation.Vertical;
        return false;
    }

    private static bool TryParseStartPosition(string text, out FormStartPosition pos)
    {
        if (string.Equals(text, "centerScreen", StringComparison.OrdinalIgnoreCase)) { pos = FormStartPosition.CenterScreen; return true; }
        if (string.Equals(text, "centerParent", StringComparison.OrdinalIgnoreCase)) { pos = FormStartPosition.CenterParent; return true; }
        if (string.Equals(text, "manual", StringComparison.OrdinalIgnoreCase)) { pos = FormStartPosition.Manual; return true; }
        if (string.Equals(text, "windowsDefault", StringComparison.OrdinalIgnoreCase)
            || string.Equals(text, "defaultLocation", StringComparison.OrdinalIgnoreCase)) { pos = FormStartPosition.WindowsDefault; return true; }
        pos = FormStartPosition.CenterScreen;
        return false;
    }

    private static bool TryParseWindowState(string text, out WindowState state)
    {
        if (string.Equals(text, "normal", StringComparison.OrdinalIgnoreCase)) { state = WindowState.Normal; return true; }
        if (string.Equals(text, "minimized", StringComparison.OrdinalIgnoreCase)) { state = WindowState.Minimized; return true; }
        if (string.Equals(text, "maximized", StringComparison.OrdinalIgnoreCase)) { state = WindowState.Maximized; return true; }
        state = WindowState.Normal;
        return false;
    }

    private static bool TryParseDialogResult(string text, out DialogResult result)
    {
        if (string.Equals(text, "none", StringComparison.OrdinalIgnoreCase)) { result = DialogResult.None; return true; }
        if (string.Equals(text, "ok", StringComparison.OrdinalIgnoreCase)) { result = DialogResult.Ok; return true; }
        if (string.Equals(text, "cancel", StringComparison.OrdinalIgnoreCase)) { result = DialogResult.Cancel; return true; }
        if (string.Equals(text, "yes", StringComparison.OrdinalIgnoreCase)) { result = DialogResult.Yes; return true; }
        if (string.Equals(text, "no", StringComparison.OrdinalIgnoreCase)) { result = DialogResult.No; return true; }
        result = DialogResult.None;
        return false;
    }

    private static bool Wrong(string name, string expected, WebLingoValue actual, WebLingoHeap heap, out WebLingoRuntimeError? error)
    {
        error = new WebLingoRuntimeError(WebLingoDiagnosticCodes.InvalidOperation,
            $"Property '{name}' expects {expected}, got {WebLingoValueFormatter.Describe(actual, heap)}.");
        return false;
    }
}
#endif
