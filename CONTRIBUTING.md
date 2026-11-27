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

`CODEBASE.md` documents the file map and the traps that have already cost
someone a day. Read the relevant section before changing a window or a store.
