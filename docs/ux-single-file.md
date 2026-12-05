# creatura ux and the single-file release

Each [release](https://github.com/egarim/creatura/releases) has `creatura` as one self-contained file. That file does
not bundle the Playwright driver (Playwright's node and its package): the driver has to run from a folder on disk, and a
single file cannot carry one. So `creatura ux run` and `creatura ux matrix`, which start a browser through Playwright,
do not run from the single file. Bare `creatura ux` says so too. They stop before starting anything, name the missing
driver, and exit non-zero (2 for bare `creatura ux`, 3 for `run` and `matrix`, as when no browser could be started).
`ux adapter`, `ux list`, `ux compare`, `ux gate` and `ux judge` need no browser and run from the single file.

To use `creatura ux`, run it through the project's own tool setup, inside the project folder (the .NET tool
carries the driver beside its assemblies):

```sh
dotnet tool run creatura ux
dotnet tool run creatura ux run --demo
```

or run it directly from a clone of the repository:

```sh
dotnet run --project src/Creatura.Cli -- ux
dotnet run --project src/Creatura.Cli -- ux run --demo
```

Either way the driver is found and `creatura ux` behaves as documented in [design-web-worlds.md](design-web-worlds.md).
A single file with a `.playwright` folder beside it, or with `PLAYWRIGHT_DRIVER_SEARCH_PATH` naming a folder that has
one, is not stopped. The release stays the same size: nothing is added to it.
