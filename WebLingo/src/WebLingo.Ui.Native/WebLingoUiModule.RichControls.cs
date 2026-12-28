#if NATIVE_CSHARP
using System.Collections.Generic;
using System.Globalization;
using Native.UI.Multiplatform;
using Native.UI.Multiplatform.Controls;
using Native.UI.Multiplatform.Data;
using Native.UI.Multiplatform.Drawing;
using Native.UI.Multiplatform.Editing;
using WebLingo.Core;
using WebLingo.Runtime;
using UiColor = Native.UI.Multiplatform.Drawing.Color;
using UiControl = Native.UI.Multiplatform.Control;

namespace WebLingo.Ui.Native;

internal enum PaintCommandKind : byte
{
    FillRect,
    DrawRect,
    FillRoundedRect,
    DrawLine,
    FillEllipse,
    DrawEllipse,
    DrawText
}

internal readonly struct PaintCommand
{
    public PaintCommandKind Kind { get; init; }
    public float X { get; init; }
    public float Y { get; init; }
    public float W { get; init; }
    public float H { get; init; }
    public float Param { get; init; }
    public UiColor Color { get; init; }
    public string? Text { get; init; }
}

internal sealed class PaintCommandList
{
    private readonly object _gate = new();
    private readonly List<PaintCommand> _commands = new();

    public void Clear()
    {
        lock (_gate) { _commands.Clear(); }
    }

    public void Add(PaintCommand cmd)
    {
        lock (_gate) { _commands.Add(cmd); }
    }

    public int Count
    {
        get { lock (_gate) { return _commands.Count; } }
    }

    public void Render(PaintBox box, Canvas canvas)
    {
        PaintCommand[] snapshot;
        lock (_gate)
        {
            if (_commands.Count == 0) return;
            snapshot = new PaintCommand[_commands.Count];
            for (var i = 0; i < snapshot.Length; i++) snapshot[i] = _commands[i];
        }
        for (var i = 0; i < snapshot.Length; i++)
        {
            var c = snapshot[i];
            switch (c.Kind)
            {
                case PaintCommandKind.FillRect:
                    canvas.FillRect(new RectF(c.X, c.Y, c.W, c.H), c.Color);
                    break;
                case PaintCommandKind.DrawRect:
                    canvas.DrawRect(new RectF(c.X, c.Y, c.W, c.H), c.Color, c.Param);
                    break;
                case PaintCommandKind.FillRoundedRect:
                    canvas.FillRoundedRect(new RectF(c.X, c.Y, c.W, c.H), c.Param, c.Color);
                    break;
                case PaintCommandKind.DrawLine:
                    canvas.DrawLine(c.X, c.Y, c.W, c.H, c.Color, c.Param);
                    break;
                case PaintCommandKind.FillEllipse:
                    canvas.FillEllipse(new RectF(c.X, c.Y, c.W, c.H), c.Color);
                    break;
                case PaintCommandKind.DrawEllipse:
                    canvas.DrawEllipse(new RectF(c.X, c.Y, c.W, c.H), c.Color, c.Param);
                    break;
                case PaintCommandKind.DrawText:
                    canvas.DrawText(c.Text ?? "", new RectF(c.X, c.Y, c.W, c.H), box.Font, c.Color, TextFlags.None);
                    break;
            }
        }
    }
}

public sealed partial class WebLingoUiModule
{
    private WebLingoNativeClass _dataGridClass = null!;
    private WebLingoNativeClass _codeEditorClass = null!;
    private WebLingoNativeClass _treeViewClass = null!;
    private WebLingoNativeClass _listViewClass = null!;
    private WebLingoNativeClass _paintBoxClass = null!;
    private WebLingoNativeClass _svgImageClass = null!;
    private WebLingoNativeClass _numericUpDownClass = null!;
    private WebLingoNativeClass _trackBarClass = null!;
    private WebLingoNativeClass _dateTimePickerClass = null!;
    private WebLingoNativeClass _richTextBoxClass = null!;

    private void RegisterRichControls(IWebLingoNativeRegistry registry)
    {
        // Enrich Tier 1 container classes already registered in _controlClasses
        if (_controlClasses.TryGetValue("TabControl", out var tabCls))
        {
            tabCls
                .DeclareProperty("tabCount", TabGetCount, null)
                .DeclareProperty("selectedIndex", TabGetSelectedIndex, TabSetSelectedIndex)
                .DeclareMethod("addTab", 1, TabAddTab)
                .DeclareMethod("getTab", 1, TabGetTab)
                .DeclareMethod("removeTabAt", 1, TabRemoveTabAt);
        }
        if (_controlClasses.TryGetValue("SplitContainer", out var splitCls))
        {
            splitCls
                .DeclareProperty("panel1", SplitGetPanel1, null)
                .DeclareProperty("panel2", SplitGetPanel2, null)
                .DeclareProperty("splitterDistance", SplitGetDistance, SplitSetDistance)
                .DeclareProperty("orientation", SplitGetOrientation, SplitSetOrientation);
        }
        if (_controlClasses.TryGetValue("GridPanel", out var gridPanelCls))
        {
            gridPanelCls
                .DeclareMethod("setColumns", 1, GridPanelSetColumns)
                .DeclareMethod("setRows", 1, GridPanelSetRows);
        }

        // DataGrid
        _dataGridClass = registry.Class("DataGrid").DeclareMadeByModule();
        _dataGridClass.DeclareConstructor(1, 1, (ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error) =>
            ConstructTypedControl(_dataGridClass, "DataGrid", a, heap, out result, out error));
        RegisterControlMembers(_dataGridClass);
        _dataGridClass
            .DeclareProperty("rowCount", DataGridGetRowCount, null)
            .DeclareProperty("columnCount", DataGridGetColumnCount, null)
            .DeclareProperty("selectedRow", DataGridGetSelectedRow, DataGridSetSelectedRow)
            .DeclareProperty("selectedColumn", DataGridGetSelectedCol, null)
            .DeclareMethod("setColumns", 1, DataGridSetColumns)
            .DeclareMethod("setRows", 1, DataGridSetRows)
            .DeclareMethod("addRow", 1, DataGridAddRow)
            .DeclareMethod("getCell", 2, DataGridGetCell)
            .DeclareMethod("setCell", 3, DataGridSetCell)
            .DeclareMethod("sortBy", 2, 1, DataGridSortBy)
            .DeclareMethod("clearRows", 0, DataGridClearRows);
        _controlClasses["DataGrid"] = _dataGridClass;
        _allHandles.Add(_dataGridClass);

        // CodeEditor
        _codeEditorClass = registry.Class("CodeEditor").DeclareMadeByModule();
        _codeEditorClass.DeclareConstructor(1, 1, (ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error) =>
            ConstructTypedControl(_codeEditorClass, "CodeEditor", a, heap, out result, out error));
        RegisterControlMembers(_codeEditorClass);
        _codeEditorClass
            .DeclareProperty("language", CodeEditorGetLanguage, CodeEditorSetLanguage)
            .DeclareProperty("readOnly", CodeEditorGetReadOnly, CodeEditorSetReadOnly)
            .DeclareProperty("showLineNumbers", CodeEditorGetLineNumbers, CodeEditorSetLineNumbers)
            .DeclareProperty("showFolding", CodeEditorGetFolding, CodeEditorSetFolding)
            .DeclareProperty("fontSize", CodeEditorGetFontSize, CodeEditorSetFontSize)
            .DeclareProperty("lineCount", CodeEditorGetLineCount, null)
            .DeclareProperty("caretOffset", CodeEditorGetCaretOffset, null)
            .DeclareMethod("goToLine", 1, CodeEditorGoToLine)
            .DeclareMethod("selectSpan", 2, CodeEditorSelectSpan);
        _controlClasses["CodeEditor"] = _codeEditorClass;
        _allHandles.Add(_codeEditorClass);

        // TreeView
        _treeViewClass = registry.Class("TreeView").DeclareMadeByModule();
        _treeViewClass.DeclareConstructor(1, 1, (ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error) =>
            ConstructTypedControl(_treeViewClass, "TreeView", a, heap, out result, out error));
        RegisterControlMembers(_treeViewClass);
        _treeViewClass
            .DeclareProperty("rootCount", TreeViewGetRootCount, null)
            .DeclareProperty("selectedText", TreeViewGetSelectedText, null)
            .DeclareProperty("checkBoxes", TreeViewGetCheckBoxes, TreeViewSetCheckBoxes)
            .DeclareMethod("addRoot", 2, 1, TreeViewAddRoot)
            .DeclareMethod("clearNodes", 0, TreeViewClearNodes);
        _controlClasses["TreeView"] = _treeViewClass;
        _allHandles.Add(_treeViewClass);

        // ListView
        _listViewClass = registry.Class("ListView").DeclareMadeByModule();
        _listViewClass.DeclareConstructor(1, 1, (ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error) =>
            ConstructTypedControl(_listViewClass, "ListView", a, heap, out result, out error));
        RegisterControlMembers(_listViewClass);
        _listViewClass
            .DeclareProperty("columnCount", ListViewGetColumnCount, null)
            .DeclareProperty("itemCount", ListViewGetItemCount, null)
            .DeclareProperty("selectedIndex", ListViewGetSelectedIndex, ListViewSetSelectedIndex)
            .DeclareMethod("addColumn", 2, 1, ListViewAddColumn)
            .DeclareMethod("addItem", 2, 1, ListViewAddItem)
            .DeclareMethod("clearItems", 0, ListViewClearItems);
        _controlClasses["ListView"] = _listViewClass;
        _allHandles.Add(_listViewClass);

        // PaintBox
        _paintBoxClass = registry.Class("PaintBox").DeclareMadeByModule();
        _paintBoxClass.DeclareConstructor(1, 1, (ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error) =>
            ConstructTypedControl(_paintBoxClass, "PaintBox", a, heap, out result, out error));
        RegisterControlMembers(_paintBoxClass);
        _paintBoxClass
            .DeclareProperty("commandCount", PaintBoxGetCommandCount, null)
            .DeclareMethod("clear", 0, PaintBoxClear)
            .DeclareMethod("fillRect", 5, PaintBoxFillRect)
            .DeclareMethod("drawRect", 6, 1, PaintBoxDrawRect)
            .DeclareMethod("fillRoundedRect", 6, PaintBoxFillRoundedRect)
            .DeclareMethod("drawLine", 6, 1, PaintBoxDrawLine)
            .DeclareMethod("fillEllipse", 5, PaintBoxFillEllipse)
            .DeclareMethod("drawEllipse", 6, 1, PaintBoxDrawEllipse)
            .DeclareMethod("drawText", 6, PaintBoxDrawText);
        _controlClasses["PaintBox"] = _paintBoxClass;
        _allHandles.Add(_paintBoxClass);

        // SvgImage
        _svgImageClass = registry.Class("SvgImage").DeclareMadeByModule();
        _svgImageClass.DeclareConstructor(1, 1, (ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error) =>
            ConstructTypedControl(_svgImageClass, "SvgImage", a, heap, out result, out error));
        RegisterControlMembers(_svgImageClass);
        _svgImageClass
            .DeclareProperty("svgXml", SvgGetXml, SvgSetXml)
            .DeclareProperty("sourcePath", SvgGetSourcePath, SvgSetSourcePath)
            .DeclareMethod("loadSvg", 1, SvgSetXml)
            .DeclareMethod("loadFile", 1, SvgSetSourcePath);
        _controlClasses["SvgImage"] = _svgImageClass;
        _allHandles.Add(_svgImageClass);

        // Additional Tier 3 input controls
        _numericUpDownClass = RegisterSimpleTier3Control(registry, "NumericUpDown");
        _trackBarClass = RegisterSimpleTier3Control(registry, "TrackBar");
        _richTextBoxClass = RegisterSimpleTier3Control(registry, "RichTextBox");

        _dateTimePickerClass = registry.Class("DateTimePicker").DeclareMadeByModule();
        _dateTimePickerClass.DeclareConstructor(1, 1, (ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error) =>
            ConstructTypedControl(_dateTimePickerClass, "DateTimePicker", a, heap, out result, out error));
        RegisterControlMembers(_dateTimePickerClass);
        _dateTimePickerClass.DeclareProperty("date", DatePickerGetDate, DatePickerSetDate);
        _controlClasses["DateTimePicker"] = _dateTimePickerClass;
        _allHandles.Add(_dateTimePickerClass);
    }

    private WebLingoNativeClass RegisterSimpleTier3Control(IWebLingoNativeRegistry registry, string typeName)
    {
        var cls = registry.Class(typeName).DeclareMadeByModule();
        cls.DeclareConstructor(1, 1, (ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error) =>
            ConstructTypedControl(cls, typeName, a, heap, out result, out error));
        RegisterControlMembers(cls);
        _controlClasses[typeName] = cls;
        _allHandles.Add(cls);
        return cls;
    }

    // TabControl
    private bool TabGetCount(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<TabControl>(a[0], heap, "TabControl", out _, out var tc, out error)) return false;
        result = WebLingoValue.FromInt64(UiSession.RunOnUiThread(() => tc.TabCount));
        return true;
    }

    private bool TabGetSelectedIndex(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<TabControl>(a[0], heap, "TabControl", out _, out var tc, out error)) return false;
        result = WebLingoValue.FromInt64(UiSession.RunOnUiThread(() => tc.SelectedIndex));
        return true;
    }

    private bool TabSetSelectedIndex(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<TabControl>(a[0], heap, "TabControl", out _, out var tc, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Int64) { error = Invalid("selectedIndex must be an integer."); return false; }
        var idx = (int)a[1].AsInt64;
        UiSession.RunOnUiThread(() => tc.SelectedIndex = idx);
        return true;
    }

    private bool TabAddTab(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<TabControl>(a[0], heap, "TabControl", out var tcHandle, out var tc, out error)) return false;
        if (a[1].Kind == WebLingoValueKind.String)
        {
            var title = heap.GetString(a[1]);
            var page = UiSession.RunOnUiThread(() => tc.AddTab(title));
            return TryWrapControl(page, owns: false, heap, out result, out error);
        }
        if (!TryGetTyped<TabPage>(a[1], heap, "TabPage", out var pageHandle, out var existing, out error)) return false;
        UiSession.RunOnUiThread(() => tc.AddTab(existing));
        tcHandle.AttachChild(pageHandle);
        result = a[1];
        return true;
    }

    private bool TabGetTab(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<TabControl>(a[0], heap, "TabControl", out _, out var tc, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Int64) { error = Invalid("Tab index must be an integer."); return false; }
        var idx = (int)a[1].AsInt64;
        var page = UiSession.RunOnUiThread(() => idx >= 0 && idx < tc.TabCount ? tc.GetTab(idx) : null);
        if (page is null) return true;
        return TryWrapControl(page, owns: false, heap, out result, out error);
    }

    private bool TabRemoveTabAt(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<TabControl>(a[0], heap, "TabControl", out _, out var tc, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Int64) { error = Invalid("Tab index must be an integer."); return false; }
        var idx = (int)a[1].AsInt64;
        UiSession.RunOnUiThread(() => tc.RemoveTabAt(idx));
        return true;
    }

    // SplitContainer
    private bool SplitGetPanel1(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<SplitContainer>(a[0], heap, "SplitContainer", out _, out var sc, out error)) return false;
        return TryWrapControl(UiSession.RunOnUiThread(() => sc.Panel1), owns: false, heap, out result, out error);
    }

    private bool SplitGetPanel2(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<SplitContainer>(a[0], heap, "SplitContainer", out _, out var sc, out error)) return false;
        return TryWrapControl(UiSession.RunOnUiThread(() => sc.Panel2), owns: false, heap, out result, out error);
    }

    private bool SplitGetDistance(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<SplitContainer>(a[0], heap, "SplitContainer", out _, out var sc, out error)) return false;
        result = WebLingoValue.FromInt64(UiSession.RunOnUiThread(() => sc.SplitterDistance));
        return true;
    }

    private bool SplitSetDistance(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<SplitContainer>(a[0], heap, "SplitContainer", out _, out var sc, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Int64) { error = Invalid("splitterDistance must be an integer."); return false; }
        var d = (int)a[1].AsInt64;
        UiSession.RunOnUiThread(() => sc.SplitterDistance = d);
        return true;
    }

    private bool SplitGetOrientation(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<SplitContainer>(a[0], heap, "SplitContainer", out _, out var sc, out error)) return false;
        return heap.TryAllocateString(UiSession.RunOnUiThread(() => sc.Orientation.ToString().ToLowerInvariant()), out result, out error);
    }

    private bool SplitSetOrientation(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<SplitContainer>(a[0], heap, "SplitContainer", out _, out var sc, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.String) { error = Invalid("orientation must be \"vertical\" or \"horizontal\"."); return false; }
        var s = heap.GetString(a[1]).ToLowerInvariant();
        if (s == "vertical") UiSession.RunOnUiThread(() => sc.Orientation = Orientation.Vertical);
        else if (s == "horizontal") UiSession.RunOnUiThread(() => sc.Orientation = Orientation.Horizontal);
        else { error = Invalid("orientation must be \"vertical\" or \"horizontal\"."); return false; }
        return true;
    }

    // GridPanel
    private bool GridPanelSetColumns(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<GridPanel>(a[0], heap, "GridPanel", out _, out var gp, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.String) { error = Invalid("Column track spec must be a string (e.g. \"120,*,2*\")."); return false; }
        var spec = heap.GetString(a[1]);
        UiSession.RunOnUiThread(() => gp.SetColumns(spec));
        return true;
    }

    private bool GridPanelSetRows(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<GridPanel>(a[0], heap, "GridPanel", out _, out var gp, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.String) { error = Invalid("Row track spec must be a string (e.g. \"Auto,*,24\")."); return false; }
        var spec = heap.GetString(a[1]);
        UiSession.RunOnUiThread(() => gp.SetRows(spec));
        return true;
    }

    // DataGrid
    private static DataTableSource EnsureTableSource(DataGrid grid)
    {
        if (grid.DataSource is DataTableSource existing) return existing;
        var src = new DataTableSource(grid);
        grid.DataSource = src;
        return src;
    }

    private bool DataGridGetRowCount(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<DataGrid>(a[0], heap, "DataGrid", out _, out var grid, out error)) return false;
        result = WebLingoValue.FromInt64(UiSession.RunOnUiThread(() => grid.RowCount));
        return true;
    }

    private bool DataGridGetColumnCount(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<DataGrid>(a[0], heap, "DataGrid", out _, out var grid, out error)) return false;
        result = WebLingoValue.FromInt64(UiSession.RunOnUiThread(() => grid.ColumnCount));
        return true;
    }

    private bool DataGridGetSelectedRow(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<DataGrid>(a[0], heap, "DataGrid", out _, out var grid, out error)) return false;
        result = WebLingoValue.FromInt64(UiSession.RunOnUiThread(() => grid.SelectedRow));
        return true;
    }

    private bool DataGridSetSelectedRow(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<DataGrid>(a[0], heap, "DataGrid", out _, out var grid, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Int64) { error = Invalid("selectedRow must be an integer."); return false; }
        var r = (int)a[1].AsInt64;
        UiSession.RunOnUiThread(() => grid.SelectCell(r, Math.Max(0, grid.SelectedColumn)));
        return true;
    }

    private bool DataGridGetSelectedCol(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<DataGrid>(a[0], heap, "DataGrid", out _, out var grid, out error)) return false;
        result = WebLingoValue.FromInt64(UiSession.RunOnUiThread(() => grid.SelectedColumn));
        return true;
    }

    private bool DataGridSetColumns(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<DataGrid>(a[0], heap, "DataGrid", out _, out var grid, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Array) { error = Invalid("setColumns expects an array of column names or maps."); return false; }
        var arr = heap.GetArray(a[1]);
        var headers = new string[arr.Count];
        var widths = new int[arr.Count];
        var editables = new bool[arr.Count];
        for (var i = 0; i < arr.Count; i++)
        {
            var item = arr[i];
            if (item.Kind == WebLingoValueKind.String)
            {
                headers[i] = heap.GetString(item);
                widths[i] = 120;
                editables[i] = true;
            }
            else if (item.Kind == WebLingoValueKind.Map)
            {
                headers[i] = ReadOptString(item, "header", heap, ReadOptString(item, "title", heap, $"Col {i + 1}"));
                widths[i] = ReadOptInt(item, "width", heap, 120);
                editables[i] = ReadOptBool(item, "editable", heap, true);
            }
            else
            {
                error = Invalid("Each column definition must be a string or map { header, width, editable }.");
                return false;
            }
        }
        UiSession.RunOnUiThread(() =>
        {
            grid.ClearColumns();
            var src = new DataTableSource(grid);
            for (var i = 0; i < headers.Length; i++)
            {
                grid.AddColumn(headers[i], widths[i], editables[i]);
                src.AddColumn(headers[i]);
            }
            grid.DataSource = src;
        });
        return true;
    }

    private bool DataGridSetRows(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<DataGrid>(a[0], heap, "DataGrid", out _, out var grid, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Array) { error = Invalid("setRows expects an array of row arrays."); return false; }
        var rowsArr = heap.GetArray(a[1]);
        var rows = new string[rowsArr.Count][];
        for (var r = 0; r < rowsArr.Count; r++)
        {
            if (rowsArr[r].Kind != WebLingoValueKind.Array) { error = Invalid("Each row must be an array of values."); return false; }
            var cells = heap.GetArray(rowsArr[r]);
            var row = new string[cells.Count];
            for (var c = 0; c < cells.Count; c++) row[c] = ValueToCellText(cells[c], heap);
            rows[r] = row;
        }
        UiSession.RunOnUiThread(() =>
        {
            var src = EnsureTableSource(grid);
            src.ClearRows();
            for (var r = 0; r < rows.Length; r++) src.AddRow(rows[r]);
            grid.Invalidate();
        });
        return true;
    }

    private bool DataGridAddRow(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<DataGrid>(a[0], heap, "DataGrid", out _, out var grid, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Array) { error = Invalid("addRow expects an array of cell values."); return false; }
        var cells = heap.GetArray(a[1]);
        var row = new string[cells.Count];
        for (var c = 0; c < cells.Count; c++) row[c] = ValueToCellText(cells[c], heap);
        var idx = UiSession.RunOnUiThread(() =>
        {
            var src = EnsureTableSource(grid);
            var i = src.AddRow(row);
            grid.Invalidate();
            return i;
        });
        result = WebLingoValue.FromInt64(idx);
        return true;
    }

    private bool DataGridGetCell(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<DataGrid>(a[0], heap, "DataGrid", out _, out var grid, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Int64 || a[2].Kind != WebLingoValueKind.Int64)
        {
            error = Invalid("getCell(row, col) expects integer indices.");
            return false;
        }
        var r = (int)a[1].AsInt64;
        var c = (int)a[2].AsInt64;
        var val = UiSession.RunOnUiThread(() => grid.DataSource is not null ? grid.DataSource.GetCellValue(r, c) : "");
        return heap.TryAllocateString(val ?? "", out result, out error);
    }

    private bool DataGridSetCell(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<DataGrid>(a[0], heap, "DataGrid", out _, out var grid, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Int64 || a[2].Kind != WebLingoValueKind.Int64)
        {
            error = Invalid("setCell(row, col, value) expects integer indices.");
            return false;
        }
        var r = (int)a[1].AsInt64;
        var c = (int)a[2].AsInt64;
        var text = ValueToCellText(a[3], heap);
        UiSession.RunOnUiThread(() =>
        {
            grid.DataSource?.SetCellValue(r, c, text);
            grid.Invalidate();
        });
        return true;
    }

    private bool DataGridSortBy(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<DataGrid>(a[0], heap, "DataGrid", out _, out var grid, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Int64) { error = Invalid("sortBy column index must be an integer."); return false; }
        var col = (int)a[1].AsInt64;
        var asc = a[2].Kind != WebLingoValueKind.Boolean || a[2].AsBoolean;
        UiSession.RunOnUiThread(() =>
        {
            grid.DataSource?.SortByColumn(col, asc);
            grid.Invalidate();
        });
        return true;
    }

    private bool DataGridClearRows(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<DataGrid>(a[0], heap, "DataGrid", out _, out var grid, out error)) return false;
        UiSession.RunOnUiThread(() =>
        {
            if (grid.DataSource is DataTableSource src) src.ClearRows();
            grid.Invalidate();
        });
        return true;
    }

    // CodeEditor
    private bool CodeEditorGetLanguage(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<CodeEditor>(a[0], heap, "CodeEditor", out _, out var ed, out error)) return false;
        return heap.TryAllocateString(UiSession.RunOnUiThread(() => ed.Language ?? ""), out result, out error);
    }

    private bool CodeEditorSetLanguage(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<CodeEditor>(a[0], heap, "CodeEditor", out _, out var ed, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.String) { error = Invalid("CodeEditor.language must be a string."); return false; }
        var lang = heap.GetString(a[1]);
        UiSession.RunOnUiThread(() => ed.Language = lang);
        return true;
    }

    private bool CodeEditorGetReadOnly(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<CodeEditor>(a[0], heap, "CodeEditor", out _, out var ed, out error)) return false;
        result = WebLingoValue.FromBoolean(UiSession.RunOnUiThread(() => ed.ReadOnly));
        return true;
    }

    private bool CodeEditorSetReadOnly(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<CodeEditor>(a[0], heap, "CodeEditor", out _, out var ed, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Boolean) { error = Invalid("CodeEditor.readOnly must be a Boolean."); return false; }
        var ro = a[1].AsBoolean;
        UiSession.RunOnUiThread(() => ed.ReadOnly = ro);
        return true;
    }

    private bool CodeEditorGetLineNumbers(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<CodeEditor>(a[0], heap, "CodeEditor", out _, out var ed, out error)) return false;
        result = WebLingoValue.FromBoolean(UiSession.RunOnUiThread(() => ed.ShowLineNumbers));
        return true;
    }

    private bool CodeEditorSetLineNumbers(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<CodeEditor>(a[0], heap, "CodeEditor", out _, out var ed, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Boolean) { error = Invalid("CodeEditor.showLineNumbers must be a Boolean."); return false; }
        var show = a[1].AsBoolean;
        UiSession.RunOnUiThread(() => ed.ShowLineNumbers = show);
        return true;
    }

    private bool CodeEditorGetFolding(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<CodeEditor>(a[0], heap, "CodeEditor", out _, out var ed, out error)) return false;
        result = WebLingoValue.FromBoolean(UiSession.RunOnUiThread(() => ed.ShowFolding));
        return true;
    }

    private bool CodeEditorSetFolding(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<CodeEditor>(a[0], heap, "CodeEditor", out _, out var ed, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Boolean) { error = Invalid("CodeEditor.showFolding must be a Boolean."); return false; }
        var show = a[1].AsBoolean;
        UiSession.RunOnUiThread(() => ed.ShowFolding = show);
        return true;
    }

    private bool CodeEditorGetFontSize(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<CodeEditor>(a[0], heap, "CodeEditor", out _, out var ed, out error)) return false;
        result = WebLingoValue.FromBinary64(UiSession.RunOnUiThread(() => (double)ed.FontSize));
        return true;
    }

    private bool CodeEditorSetFontSize(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<CodeEditor>(a[0], heap, "CodeEditor", out _, out var ed, out error)) return false;
        if (!TryAsFloat(a[1], out var sz) || sz <= 0f) { error = Invalid("CodeEditor.fontSize must be a positive number."); return false; }
        UiSession.RunOnUiThread(() => ed.FontSize = sz);
        return true;
    }

    private bool CodeEditorGetLineCount(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<CodeEditor>(a[0], heap, "CodeEditor", out _, out var ed, out error)) return false;
        result = WebLingoValue.FromInt64(UiSession.RunOnUiThread(() => ed.Document.LineCount));
        return true;
    }

    private bool CodeEditorGetCaretOffset(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<CodeEditor>(a[0], heap, "CodeEditor", out _, out var ed, out error)) return false;
        result = WebLingoValue.FromInt64(UiSession.RunOnUiThread(() => ed.CaretOffset));
        return true;
    }

    private bool CodeEditorGoToLine(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<CodeEditor>(a[0], heap, "CodeEditor", out _, out var ed, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Int64) { error = Invalid("goToLine expects a zero-based line integer."); return false; }
        var line = (int)a[1].AsInt64;
        UiSession.RunOnUiThread(() => ed.GoToLine(line));
        return true;
    }

    private bool CodeEditorSelectSpan(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<CodeEditor>(a[0], heap, "CodeEditor", out _, out var ed, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Int64 || a[2].Kind != WebLingoValueKind.Int64)
        {
            error = Invalid("selectSpan(start, length) expects integers.");
            return false;
        }
        var start = (int)a[1].AsInt64;
        var len = (int)a[2].AsInt64;
        UiSession.RunOnUiThread(() => ed.SelectSpan(start, len));
        return true;
    }

    // TreeView
    private bool TreeViewGetRootCount(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<TreeView>(a[0], heap, "TreeView", out _, out var tv, out error)) return false;
        result = WebLingoValue.FromInt64(UiSession.RunOnUiThread(() => tv.RootCount));
        return true;
    }

    private bool TreeViewGetSelectedText(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<TreeView>(a[0], heap, "TreeView", out _, out var tv, out error)) return false;
        var sel = UiSession.RunOnUiThread(() => tv.SelectedNode?.Text);
        return sel is null || heap.TryAllocateString(sel, out result, out error);
    }

    private bool TreeViewGetCheckBoxes(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<TreeView>(a[0], heap, "TreeView", out _, out var tv, out error)) return false;
        result = WebLingoValue.FromBoolean(UiSession.RunOnUiThread(() => tv.CheckBoxes));
        return true;
    }

    private bool TreeViewSetCheckBoxes(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<TreeView>(a[0], heap, "TreeView", out _, out var tv, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Boolean) { error = Invalid("TreeView.checkBoxes must be a Boolean."); return false; }
        var v = a[1].AsBoolean;
        UiSession.RunOnUiThread(() => tv.CheckBoxes = v);
        return true;
    }

    private bool TreeViewAddRoot(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<TreeView>(a[0], heap, "TreeView", out _, out var tv, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.String) { error = Invalid("addRoot expects a string text."); return false; }
        var text = heap.GetString(a[1]);
        string[]? childTexts = null;
        if (a[2].Kind == WebLingoValueKind.Array)
        {
            var arr = heap.GetArray(a[2]);
            childTexts = new string[arr.Count];
            for (var i = 0; i < arr.Count; i++) childTexts[i] = ValueToCellText(arr[i], heap);
        }
        UiSession.RunOnUiThread(() =>
        {
            var root = tv.AddRoot(text);
            if (childTexts is not null)
            {
                for (var i = 0; i < childTexts.Length; i++) root.AddChild(childTexts[i]);
            }
            if (tv.SelectedNode is null) tv.SelectedNode = root;
        });
        return true;
    }

    private bool TreeViewClearNodes(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<TreeView>(a[0], heap, "TreeView", out _, out var tv, out error)) return false;
        UiSession.RunOnUiThread(() => tv.ClearNodes());
        return true;
    }

    // ListView
    private bool ListViewGetColumnCount(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ListView>(a[0], heap, "ListView", out _, out var lv, out error)) return false;
        result = WebLingoValue.FromInt64(UiSession.RunOnUiThread(() => lv.ColumnCount));
        return true;
    }

    private bool ListViewGetItemCount(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ListView>(a[0], heap, "ListView", out _, out var lv, out error)) return false;
        result = WebLingoValue.FromInt64(UiSession.RunOnUiThread(() => lv.ItemCount));
        return true;
    }

    private bool ListViewGetSelectedIndex(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ListView>(a[0], heap, "ListView", out _, out var lv, out error)) return false;
        result = WebLingoValue.FromInt64(UiSession.RunOnUiThread(() => lv.SelectedIndex));
        return true;
    }

    private bool ListViewSetSelectedIndex(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ListView>(a[0], heap, "ListView", out _, out var lv, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.Int64) { error = Invalid("selectedIndex must be an integer."); return false; }
        var idx = (int)a[1].AsInt64;
        UiSession.RunOnUiThread(() => lv.SelectedIndex = idx);
        return true;
    }

    private bool ListViewAddColumn(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ListView>(a[0], heap, "ListView", out _, out var lv, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.String) { error = Invalid("Column header must be a string."); return false; }
        var text = heap.GetString(a[1]);
        var width = a[2].Kind == WebLingoValueKind.Int64 ? (int)Math.Max(20, a[2].AsInt64) : 120;
        UiSession.RunOnUiThread(() => lv.AddColumn(text, width));
        return true;
    }

    private bool ListViewAddItem(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ListView>(a[0], heap, "ListView", out _, out var lv, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.String) { error = Invalid("Item text must be a string."); return false; }
        var text = heap.GetString(a[1]);
        string[]? subs = null;
        if (a[2].Kind == WebLingoValueKind.Array)
        {
            var arr = heap.GetArray(a[2]);
            subs = new string[arr.Count];
            for (var i = 0; i < arr.Count; i++) subs[i] = ValueToCellText(arr[i], heap);
        }
        var idx = UiSession.RunOnUiThread(() => lv.AddItem(text, subs));
        result = WebLingoValue.FromInt64(idx);
        return true;
    }

    private bool ListViewClearItems(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<ListView>(a[0], heap, "ListView", out _, out var lv, out error)) return false;
        UiSession.RunOnUiThread(() => lv.ClearItems());
        return true;
    }

    // PaintBox
    private static PaintCommandList EnsurePaintCommands(PaintBox box)
    {
        if (box.Tag is PaintCommandList list) return list;
        list = new PaintCommandList();
        box.Tag = list;
        box.Paint += (Component sender, ref PaintEvent e) => list.Render(box, e.Canvas);
        return list;
    }

    private bool PaintBoxGetCommandCount(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<PaintBox>(a[0], heap, "PaintBox", out _, out var box, out error)) return false;
        result = WebLingoValue.FromInt64(UiSession.RunOnUiThread(() => box.Tag is PaintCommandList list ? list.Count : 0));
        return true;
    }

    private bool PaintBoxClear(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<PaintBox>(a[0], heap, "PaintBox", out _, out var box, out error)) return false;
        UiSession.RunOnUiThread(() => { if (box.Tag is PaintCommandList list) list.Clear(); box.Invalidate(); });
        return true;
    }

    private bool PaintBoxFillRect(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<PaintBox>(a[0], heap, "PaintBox", out _, out var box, out error)) return false;
        if (!TryReadRectAndColor(a, 1, heap, out var x, out var y, out var w, out var h, out var color, out error)) return false;
        UiSession.RunOnUiThread(() =>
        {
            EnsurePaintCommands(box).Add(new PaintCommand { Kind = PaintCommandKind.FillRect, X = x, Y = y, W = w, H = h, Color = color });
            box.Invalidate();
        });
        return true;
    }

    private bool PaintBoxDrawRect(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<PaintBox>(a[0], heap, "PaintBox", out _, out var box, out error)) return false;
        if (!TryReadRectAndColor(a, 1, heap, out var x, out var y, out var w, out var h, out var color, out error)) return false;
        var stroke = TryAsFloat(a[6], out var sw) ? sw : 1f;
        UiSession.RunOnUiThread(() =>
        {
            EnsurePaintCommands(box).Add(new PaintCommand { Kind = PaintCommandKind.DrawRect, X = x, Y = y, W = w, H = h, Param = stroke, Color = color });
            box.Invalidate();
        });
        return true;
    }

    private bool PaintBoxFillRoundedRect(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<PaintBox>(a[0], heap, "PaintBox", out _, out var box, out error)) return false;
        if (!TryAsFloat(a[1], out var x) || !TryAsFloat(a[2], out var y) || !TryAsFloat(a[3], out var w) || !TryAsFloat(a[4], out var h)
            || !TryAsFloat(a[5], out var radius) || a[6].Kind != WebLingoValueKind.String || !UiColor.TryParse(heap.GetString(a[6]), out var color))
        {
            error = Invalid("fillRoundedRect(x, y, w, h, radius, color) expects numbers and a color string.");
            return false;
        }
        UiSession.RunOnUiThread(() =>
        {
            EnsurePaintCommands(box).Add(new PaintCommand { Kind = PaintCommandKind.FillRoundedRect, X = x, Y = y, W = w, H = h, Param = radius, Color = color });
            box.Invalidate();
        });
        return true;
    }

    private bool PaintBoxDrawLine(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<PaintBox>(a[0], heap, "PaintBox", out _, out var box, out error)) return false;
        if (!TryReadRectAndColor(a, 1, heap, out var x1, out var y1, out var x2, out var y2, out var color, out error)) return false;
        var stroke = TryAsFloat(a[6], out var sw) ? sw : 1f;
        UiSession.RunOnUiThread(() =>
        {
            EnsurePaintCommands(box).Add(new PaintCommand { Kind = PaintCommandKind.DrawLine, X = x1, Y = y1, W = x2, H = y2, Param = stroke, Color = color });
            box.Invalidate();
        });
        return true;
    }

    private bool PaintBoxFillEllipse(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<PaintBox>(a[0], heap, "PaintBox", out _, out var box, out error)) return false;
        if (!TryReadRectAndColor(a, 1, heap, out var x, out var y, out var w, out var h, out var color, out error)) return false;
        UiSession.RunOnUiThread(() =>
        {
            EnsurePaintCommands(box).Add(new PaintCommand { Kind = PaintCommandKind.FillEllipse, X = x, Y = y, W = w, H = h, Color = color });
            box.Invalidate();
        });
        return true;
    }

    private bool PaintBoxDrawEllipse(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<PaintBox>(a[0], heap, "PaintBox", out _, out var box, out error)) return false;
        if (!TryReadRectAndColor(a, 1, heap, out var x, out var y, out var w, out var h, out var color, out error)) return false;
        var stroke = TryAsFloat(a[6], out var sw) ? sw : 1f;
        UiSession.RunOnUiThread(() =>
        {
            EnsurePaintCommands(box).Add(new PaintCommand { Kind = PaintCommandKind.DrawEllipse, X = x, Y = y, W = w, H = h, Param = stroke, Color = color });
            box.Invalidate();
        });
        return true;
    }

    private bool PaintBoxDrawText(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<PaintBox>(a[0], heap, "PaintBox", out _, out var box, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.String || !TryReadRectAndColor(a, 2, heap, out var x, out var y, out var w, out var h, out var color, out error))
        {
            error ??= Invalid("drawText(text, x, y, w, h, color) expects a string, coordinates, and a color.");
            return false;
        }
        var text = heap.GetString(a[1]);
        UiSession.RunOnUiThread(() =>
        {
            EnsurePaintCommands(box).Add(new PaintCommand { Kind = PaintCommandKind.DrawText, X = x, Y = y, W = w, H = h, Color = color, Text = text });
            box.Invalidate();
        });
        return true;
    }

    // SvgImage
    private bool SvgGetXml(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<SvgImage>(a[0], heap, "SvgImage", out _, out var svg, out error)) return false;
        return heap.TryAllocateString(UiSession.RunOnUiThread(() => svg.SvgXml ?? ""), out result, out error);
    }

    private bool SvgSetXml(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<SvgImage>(a[0], heap, "SvgImage", out _, out var svg, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.String) { error = Invalid("SVG XML must be a string."); return false; }
        var xml = heap.GetString(a[1]);
        UiSession.RunOnUiThread(() => svg.SvgXml = xml);
        return true;
    }

    private bool SvgGetSourcePath(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<SvgImage>(a[0], heap, "SvgImage", out _, out var svg, out error)) return false;
        return heap.TryAllocateString(UiSession.RunOnUiThread(() => svg.SourcePath ?? ""), out result, out error);
    }

    private bool SvgSetSourcePath(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<SvgImage>(a[0], heap, "SvgImage", out _, out var svg, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.String) { error = Invalid("SVG file path must be a string."); return false; }
        var path = heap.GetString(a[1]);
        UiSession.RunOnUiThread(() => svg.SourcePath = path);
        return true;
    }

    // DateTimePicker
    private bool DatePickerGetDate(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<DateTimePicker>(a[0], heap, "DateTimePicker", out _, out var dp, out error)) return false;
        return heap.TryAllocateString(UiSession.RunOnUiThread(() => dp.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), out result, out error);
    }

    private bool DatePickerSetDate(ReadOnlySpan<WebLingoValue> a, WebLingoHeap heap, out WebLingoValue result, out WebLingoRuntimeError? error)
    {
        result = WebLingoValue.Null;
        if (!TryGetTyped<DateTimePicker>(a[0], heap, "DateTimePicker", out _, out var dp, out error)) return false;
        if (a[1].Kind != WebLingoValueKind.String
            || !DateTime.TryParseExact(heap.GetString(a[1]), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            error = Invalid("DateTimePicker.date expects an ISO date string \"yyyy-MM-dd\".");
            return false;
        }
        UiSession.RunOnUiThread(() => dp.Value = parsed);
        return true;
    }

    private static bool TryAsFloat(WebLingoValue v, out float value)
    {
        if (v.Kind == WebLingoValueKind.Int64) { value = v.AsInt64; return true; }
        if (v.Kind == WebLingoValueKind.Binary64) { value = (float)v.AsBinary64; return true; }
        value = 0f;
        return false;
    }

    private static bool TryReadRectAndColor(ReadOnlySpan<WebLingoValue> a, int start, WebLingoHeap heap,
        out float x, out float y, out float w, out float h, out UiColor color, out WebLingoRuntimeError? error)
    {
        x = y = w = h = 0f;
        color = UiColor.Black;
        error = null;
        if (!TryAsFloat(a[start], out x) || !TryAsFloat(a[start + 1], out y)
            || !TryAsFloat(a[start + 2], out w) || !TryAsFloat(a[start + 3], out h)
            || a[start + 4].Kind != WebLingoValueKind.String
            || !UiColor.TryParse(heap.GetString(a[start + 4]), out color))
        {
            error = Invalid("Expected numeric coordinates (x, y, w, h) and a color string (e.g. \"#RRGGBB\").");
            return false;
        }
        return true;
    }

    private static int ReadOptInt(WebLingoValue options, string key, WebLingoHeap heap, int fallback)
    {
        if (options.Kind != WebLingoValueKind.Map) return fallback;
        var count = heap.MapCount(options);
        for (var i = 0; i < count; i++)
        {
            var (k, v) = heap.MapEntryAt(options, i);
            if (k.Kind == WebLingoValueKind.String
                && string.Equals(heap.GetString(k), key, StringComparison.OrdinalIgnoreCase)
                && v.Kind == WebLingoValueKind.Int64)
            {
                return (int)v.AsInt64;
            }
        }
        return fallback;
    }

    private static string ValueToCellText(WebLingoValue v, WebLingoHeap heap) => v.Kind switch
    {
        WebLingoValueKind.String => heap.GetString(v),
        WebLingoValueKind.Int64 => v.AsInt64.ToString(CultureInfo.InvariantCulture),
        WebLingoValueKind.Binary64 => v.AsBinary64.ToString(CultureInfo.InvariantCulture),
        WebLingoValueKind.Boolean => v.AsBoolean ? "true" : "false",
        WebLingoValueKind.Null => "",
        _ => WebLingoValueFormatter.Format(v, heap)
    };
}
#endif
