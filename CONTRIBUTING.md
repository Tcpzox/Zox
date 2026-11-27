# Open a pull request

Small, focused pull requests are the easiest to merge. Before you send one:

```powershell
dotnet build Zox.slnx
dotnet test  Zox.slnx
```

Both must be clean. `Zox.Core` stays free of WPF references so it can be tested
without a UI, and a change to injection, offsets or flag parsing should come
with a test in `tests/Zox.Core.Tests`.

For UI work, run the window probe — a missing `StaticResource` key builds green
and kills the window at load:

```powershell
dotnet run --project tools/NavProbe
```

Every window is styled from `src/Zox.App/Assets/Branding/ZoxTheme.xaml`. A
`StaticResource` key that does not exist builds green and kills the window at
load, so check the key before you use it.

By contributing you agree that your changes are licensed under the same
[terms as the project](LICENSE).
