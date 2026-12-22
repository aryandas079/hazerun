# Contributing to HazeRun

Thank you for contributing to HazeRun!

## Development Prerequisites

- Windows 10/11 (`x64` or `ARM64`)
- Visual Studio 2022/2026 with **.NET Desktop Development** and **Windows App SDK / WinUI 3** workloads
- .NET 8 SDK
- Python 3.12 (for catalogue and helper scripts)

## Getting Started

```powershell
git clone https://github.com/aryandas079/hazerun.git
cd hazerun
dotnet run --project tests\HazeRun.Checks\HazeRun.Checks.csproj -c Release
```

### Build the App

```powershell
msbuild src\HazeRun\HazeRun.csproj `
  /t:Build `
  /p:Configuration=Release `
  /p:Platform=x64 `
  /p:AppxPackageSigningEnabled=false `
  /p:GenerateAppxPackageOnBuild=true `
  /p:UapAppxPackageBuildMode=SideloadOnly `
  /p:AppxBundle=Never
```

## Contribution Guidelines

1. **Keep changes minimal and focused** on a single fix or feature.
2. **Respect licensing & Store compliance:**
   - Do **not** add macOS or iOS download/execution support.
   - Do **not** bundle proprietary OS images, unauthorized Google Mobile Services, or activation bypasses.
   - Only add official, legally distributable download sources to the OS catalogue.
3. **Bump versions properly** when changing packaged builds (`src/Directory.Build.props` and `src/HazeRun/Package.appxmanifest`).
4. **Never log raw secrets, URLs, or user file paths** in `events.log` or unredacted UI messages.
5. **Test before opening a PR:**
   - All checks in `tests/HazeRun.Checks` must pass.
   - Build both `HazeRun.Core` and `HazeRun` cleanly in Release mode.

## Pull Request Process

1. Fork the repository and create a feature branch from `main`.
2. Make your changes and verify all automated checks pass.
3. Open a pull request describing what changed, why, and how you tested it.

## Code of Conduct

By participating, you agree to follow our [Code of Conduct](CODE_OF_CONDUCT.md).
