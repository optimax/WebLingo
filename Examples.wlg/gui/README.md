# Native GUI Examples (`ui:native`)

These desktop GUI examples use the optional native-only `ui:native` module (`ui/native.dll` on Windows, `ui/native.so` on Linux, `ui/native.dylib` on macOS) backed by `Native.UI.Multiplatform`. They require a native WebLingo build compiled with `ui:native` and are run with `weblingow` (Windows, no console window) or `weblingo`.

| File | What it shows |
| --- | --- |
| `hello-ui.wlg` | Imperative `Form`, `StackPanel`, `Label`, `Button`, `CheckBox`, `StatusBar`, and an `async` click handler |
| `settings.nuiform` | Declarative `.nuiform` v2.1 layout editable in `FormDesigner.exe` with `{Bind ...}` and `OnClick` attributes |
| `settings-app.wlg` | Loading `settings.nuiform` via `ui.loadForm`, binding `ui.Observable` values via `form.bindModel`, and wiring handlers via `form.bindHandlers` |

Run from this folder with a native build on `PATH`:

```powershell
weblingow hello-ui.wlg
weblingow settings-app.wlg
```
