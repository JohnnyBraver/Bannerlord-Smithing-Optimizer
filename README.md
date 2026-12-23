# Smithing Optimizer

Optimize smithing designs for profit or damage directly from the forge screen.

## Build and test

Clone this repository as **Bannerlord-Smithing-Optimizer** directly inside
[Bannerlord-Dev-Environment](https://github.com/JohnnyBraver/Bannerlord-Dev-Environment).
Configure the installed game and third-party modules there. See the
[manifest](SmithingOptimizer/SubModule.xml) for the module ID and declared dependencies.

Clone `Bannerlord-Automation-Core` beside this folder for the shared engine and test fixtures.

From this repository in PowerShell on Windows, run

~~~powershell
../scripts/build.ps1 -Repository .
../scripts/test.ps1 -Repository .
../scripts/package.ps1 -Repository .
~~~

For standalone compilation, set BannerlordGameRoot and run
`dotnet build SmithingOptimizer/SmithingOptimizer.csproj -c Release` with the same siblings.
Packaging creates a local ZIP under artifacts/. Deployment is separate.

## Releases and history

Write release notes in [CHANGELOG.md](CHANGELOG.md). The current Nexus
page is [DESCRIPTION.bbcode](DESCRIPTION.bbcode) and its summary is in
[bannerlord.json](bannerlord.json). Keep the Nexus change summary manual.
Use the environment release guide for creating an inventory and a draft.

The fixed tag **migration/environment-v1** marks adoption of the shared
environment's v1 workflow. The tag annotation records the environment
commit at migration. The workflow's v1 tag can advance independently.
The parent commit is the reconstructed main snapshot.
[Commit mappings](history/commits.tsv) and [branch and tag mappings](history/refs.tsv)
record the split from Bannerlord-Automation-Mods before that transition.
The ref table lists commit IDs, including the commits behind annotated tags.
A false retained flag means the projected commit collapsed into earlier history.
Historical builds with lock files require the corresponding archived sibling
sources and replay configuration. Current development uses live siblings.
