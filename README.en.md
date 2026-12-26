# Alexish Archive

**English** · [Русский](README.md) · [Release notes](RELEASE-NOTES.md) · [MIT license](LICENSE)

**1.0.0 · Windows x64 · PostgreSQL 18 · Schema 36**

Find a conversation even when you can only remember a phrase and have forgotten which AI service you used. Alexish Archive keeps your conversations on your PC. Search across services, open a result in context, follow alternate replies and review saved attachments. You can still read imported conversations if you lose access to the original account.

**[Download for Windows x64](https://github.com/Alexish-AI/alexish-archive-windows/releases/download/v1.0.0/Alexish-Archive-1.0.0-setup.exe)** · [Release 1.0.0](https://github.com/Alexish-AI/alexish-archive-windows/releases/tag/v1.0.0) · [SHA-256](https://github.com/Alexish-AI/alexish-archive-windows/releases/download/v1.0.0/SHA256.txt) · [Discussions](https://github.com/Alexish-AI/alexish-archive-windows/discussions)

Only the EXE is needed to install the app. The installer is unsigned. Check its SHA-256 before running it.

![The conversation list and reader with sample conversations](docs/showcase/chats-en.png)

## From a download to your first search

1. Download `Alexish-Archive-1.0.0-setup.exe` and `SHA256.txt` from [Releases](https://github.com/Alexish-AI/alexish-archive-windows/releases). You can leave the source code and browser extension for later.
2. Check the installer hash using the command below. Run the installer as your Windows user, choose your language and select the program folder. In the setup wizard, create your archive in a separate empty folder. You can finish the optional steps later.
3. Request an official export from your AI provider. In **Settings → Import and collection**, select **Import export**, choose the source and open your export. If the file contains no account identifier, give that account a name and use the same name for future imports.
4. When the import finishes, search for a phrase you remember. Open the conversation and use **+** and **−** to adjust the text size. Press **F1** for offline help.
5. Choose a backup location on a separate drive. The original export stays in place by default.

<details>
<summary>Check the installer hash in PowerShell</summary>

Open PowerShell in the folder containing the downloaded files and run this command.

```powershell
Get-FileHash -Algorithm SHA256 -LiteralPath '.\Alexish-Archive-1.0.0-setup.exe'
```

Compare the `Hash` field with the installer entry in `SHA256.txt`. If they differ, do not run the file.

</details>

## Supported sources

| Source | How to bring in data |
| --- | --- |
| ChatGPT and Claude | Import official ZIP or JSON exports. Automatic website crawling is disabled for both services. |
| DeepSeek, Gemini and Grok | Import DeepSeek v3 ZIPs, Russian-language Gemini HTML history from Google Takeout or Grok ZIPs. |
| Codex and DeepSeek Harness | Use local Codex logs or the [Harness plugin](docs/DSH.md) for sessions, messages and technical events. |
| Chromium browsers | Optionally connect the [extension](extension/manifest.json) for ChatGPT, Claude, Grok, Kimi, DeepSeek or Gemini. Coverage depends on the provider and your permissions. |

Only content available from the source can be saved. If the export contains just a link, the original attachment may be unavailable. When an import conflicts with a local edit, you can compare both versions with the original before deciding what to keep.

## Local storage and permissions

- **Search** runs on your computer. Reading and text search work without an AI account or model key. Folder monitoring is opt-in.
- **Model access** is optional. Give a connected model a profile, select the collections it may read and review what it may send to the provider. You can exclude individual conversations. Filesystem access granted to an agent separately falls outside these controls.
- **Backups** can include the database, attachments and original exports. The optional SFTP destination uses a remote server. Store backups separately from your working archive.
- **Closing the browser tab** leaves the app running. Choose Exit in the system tray to stop background processing.
- **Updates** are manual. The app can check a local folder for newer installers. It does not download or install releases from the internet. Back up your archive and exit the app from the tray before upgrading.

**Disk space for upgrades.** Allow at least four times the size of your active archive plus 2 GiB of free space on the data drive. For a 10 GiB archive, that means at least 42 GiB free. Each upgrade retains previous files and recovery copies, so disk usage grows. Avoid deleting nested folders by hand because they may contain the active archive.

The installer includes .NET and PostgreSQL. If Windows needs the Microsoft Visual C++ x64 runtime, the installer can use a signed `vc_redist.x64.exe` placed beside it or request permission to download it. Windows may require administrator approval for that component.

The interface and offline help support English, Russian, Spanish, German, French, Brazilian Portuguese, Simplified Chinese, Japanese, Korean and Arabic.

## Integrations and development

To use the optional browser extension, open your Chromium browser's extensions page, enable developer mode and load the unpacked `extension` folder from the installation directory. Request pairing in the extension and review the allowed sources in the app. The extension requires a running browser. Check the [collection policy](docs/COLLECTION-POLICY.md) before enabling a source.

For MCP, create a model profile in Connections. Use the generated settings in your client. The local MCP process runs `Alexish.Archive.exe --mcp` and reads `ALEXISH_ARCHIVE_URL` and `ALEXISH_ARCHIVE_TOKEN` from its environment. Keep the token private.

For a development build on Windows, install the .NET 10 SDK and run the following command at the repository root.

```powershell
dotnet build src/Archive/Archive.csproj
```

Building the installer also requires PostgreSQL 18.6 for Windows and NSIS 3.13. Node.js, Python 3.11+ and Git are used for tests and packaging. Run database integration tests only on disposable test data. The [build instructions](README.md#сборка-и-проверка), [installer guide](docs/SETUP.md), [packaging guide](docs/RELEASE-PACKAGING.md), [import guide](docs/IMPORT.md) and [API reference](docs/ACCESS.md) are in Russian.

## Feedback and licensing

[Report an issue](https://github.com/Alexish-AI/alexish-archive-windows/issues) with your Windows version, app version, steps to reproduce and expected result. Remove personal conversations, names, credentials and local paths from examples. For sensitive reports, email [contact@alexish.ru](mailto:contact@alexish.ru). Please keep your archive private.

Copyright © 2026 Alexish AI. The code is available under the [MIT license](LICENSE). Your conversations remain yours. See [third-party notices](THIRD-PARTY-NOTICES.md) for dependency licenses.
