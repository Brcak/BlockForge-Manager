# BlockForge Manager

Independent Minecraft content manager. **Early preview — stop Minecraft/server before changing content.**

## Current scope
- Multiple profiles with separate existing game directories, manually selected version and loader; standard Java and Bedrock folder detection.
- Java JAR/ZIP import, listing, enable/disable, removal and per-file history/restore.
- Modrinth search filtered by game version, project category and relevant loader; stable release download with SHA-512 verification. Required dependencies are counted, not resolved. Updating an existing filename backs it up; differing filenames must be managed manually to avoid duplicates.
- Windows application release check at startup (opt out in settings), About > Check for updates, previous executable rollback and startup-failure recovery. No silent installation; user confirms.
- Bedrock profiles can be registered, but pack installation/listing, world-aware datapacks, remote servers, dependency resolution and other repositories are not implemented yet.

## Build
Install .NET 10 SDK. Run `dotnet run` or `dotnet run -- --self-test`.
Windows CI publishes a single-file self-contained x64 executable and checksum. CI builds Setup.exe with Inno Setup (per-user installation, optional desktop shortcut). A successful main build publishes a release only if the project version is new; stable tags must match the project version. Update checks use published stable releases. The update checksum verifies integrity but is not a code signature. The repository and release publisher must be trusted. Linux/macOS packaging is not yet provided.

## Safety
Backups cover individual content files, not worlds or complete game directories. Enable/disable creates two snapshots (source and destination); restore both if reversing a rename. Only use trusted mods and plugins; archive validation is not a malware scanner. Profiles do not launch or install Minecraft. Back up worlds independently. App updater requires a writable install folder and retains one previous version.
