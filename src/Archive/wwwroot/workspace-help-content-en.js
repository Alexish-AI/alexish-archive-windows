export default {
  groups: [
    { title: "Getting started", ids: ["start", "import", "update"] },
    { title: "Finding and reading", ids: ["search", "chats", "dates", "zoom", "missing"] },
    { title: "Organising materials", ids: ["projects", "library", "memory", "archive"] },
    { title: "Reliability and moving", ids: ["journal", "conflicts", "backup", "storage", "diagnostics"] },
    { title: "Settings and access", ids: ["settings", "access", "llm"] }
  ],
  topics: {
    start: {
      title: "Installation and first launch",
      summary: "The archive runs on this computer and keeps chats, attachments and settings in a local folder. Everyday work does not need models or a network connection.",
      steps: [
        "Run the Alexish Archive installer under your own Windows account, choose the language and the program folder. Administrator rights are not required for a per-user installation.",
        "Follow the setup wizard: choose a theme and a separate data folder, then enable auto-import, backups and models if you want them. Optional steps can be skipped with “Set up later”.",
        "After you choose a browser, the “Search” section opens. You can run the wizard again from “Settings” → “General” with “Run setup wizard”.",
        "Closing the tab does not stop the archive: it keeps working in the tray. Exit through the tray icon to stop both the service and PostgreSQL.",
        "The ⓘ button next to a section heading or the F1 key opens the instructions for the current section. The “Back to” button returns to the same place and preserves filters, selection and scroll position."
      ],
      note: "Installation requires a local Windows disk with file permissions. Network folders and symbolic links are not supported.",
      keywords: ["install", "first launch", "wizard", "tray", "F1", "help", "setup", "start"]
    },
    import: {
      title: "Importing exports",
      summary: "The archive accepts official exports from ChatGPT, Claude, DeepSeek, Gemini and Grok, as well as its own Archive format. Import runs locally.",
      steps: [
        "Open “Settings” → “Import and collection” and click “Import export”. Choose the source and file: ChatGPT and Claude accept ZIP or JSON, DeepSeek needs a version 3 ZIP, Gemini needs Google Takeout with the Russian-language HTML activity history, and Grok needs an xAI ZIP.",
        "Enter a permanent account label. Use different labels for different accounts, and keep the previous label when importing the same account again.",
        "To watch folders automatically, click “Auto-import” in the same section, add local folders, optionally enter an account for each folder, choose what to do with the source file and click “Save settings”.",
        "Turn on “Enable automatic import” and, if needed, notifications, then click “Check downloads”. “Stop scan” interrupts the current pass, while “Pause auto-import” stops new automatic jobs.",
        "Check progress and results under “Queue and history”, originals under “Originals”, and disputed updates under “Conflicts”."
      ],
      note: "The Downloads folder is read-only for the archive: files cannot be moved out of it or saved into it. From mixed Gemini Takeout and xAI ZIP files only the permitted part is stored.",
      keywords: ["import", "export", "auto-import", "downloads", "chatgpt", "claude", "deepseek", "gemini", "grok", "archive"]
    },
    search: {
      title: "Chats and search",
      summary: "Global search finds chats, messages, attachments, memory, projects, libraries and technical events within the records you may see.",
      steps: [
        "In “Search”, enter words or a phrase. “Words and phrases” uses the PostgreSQL full-text index; “Exact text / code” looks for a literal occurrence, including punctuation and code fragments.",
        "Expand “Filters” on the left and, if needed, restrict type, format, name, size, dates, model, source, project or archive visibility. Conditions apply immediately.",
        "Click “Search” or press Enter. The result count and search progress appear above the list; “Cancel search” stops a long request.",
        "Select a row to open the item in “Preview”. For a found fragment, use the highlighting and the “Open chat” or “Open in preview” button.",
        "Save a useful combination of conditions with “Save preset”; up to 20 presets are available in the “Search preset” list. “Reset filters” clears the conditions."
      ],
      note: "The “Chats” section has filters for source, model and category. “Search” also has a separate “With LLM” mode: it sends the question and excerpts only to the selected model and only after confirmation.",
      keywords: ["search", "chats", "filters", "find", "fts", "exact", "preset", "search with llm"]
    },
    chats: {
      title: "Chats and reading",
      summary: "The “Chats” section lists conversations; the preview on the right shows messages, attachments, branches and edit history.",
      steps: [
        "Open “Chats” and select a conversation in the list or sort the list by title. You can filter the list by source, model and category.",
        "In the preview, scroll through the conversation: the feed loads messages as you scroll. Buttons in the chat header jump to the beginning or end and change display options.",
        "Open the message display settings with the gear button: message dates and times are on by default, while technical fields can be shown separately.",
        "Use “Find in chat” to search inside a conversation. Bookmarks help you return to a message, and the branches panel shows alternate replies when they were saved in the source.",
        "“Edit” creates a working copy: the original and the history remain available. The reading position is remembered separately for every chat."
      ],
      note: "You can assign a chat category manually through “Actions”; a manual choice takes priority over a model suggestion.",
      keywords: ["chats", "conversation", "reading", "preview", "bookmarks", "branches", "edit", "category"]
    },
    dates: {
      title: "Chat list dates (0.8.2)",
      summary: "Since version 0.8.2 the date column in “Chats” shows the date meaning you selected instead of always showing the archive modification date.",
      steps: [
        "Open “Chats” and click “Columns and formats” above the list. In “Date in chat list” choose one of: “Last message”, “Conversation created”, “Added to Archive” or “Modified in Archive”.",
        "“Last message” is the new default: it is the latest date of a user or assistant message according to the source timestamp. Import and edit times are not used.",
        "“Conversation created” uses the creation date from the source. If it is missing, the date of the first known message is shown with “≈” and an explanation in the tooltip.",
        "“Added to Archive” and “Modified in Archive” are separate explicit modes. They do not replace the conversation date and are not applied automatically instead of the last message.",
        "The date and time of each message are enabled independently in the chat display settings. Service dates such as import time are hidden in the normal preview."
      ],
      note: "After the update, the old combination of “Modified in Archive” for date sorting is switched once to “Last message”. An explicitly selected mode is kept across restarts.",
      keywords: ["dates", "0.8.2", "last message", "conversation created", "added", "modified", "≈", "chats"]
    },
    zoom: {
      title: "Text zoom",
      summary: "Zoom changes only the text size in the reading area and does not enlarge lists, panels or the archive header.",
      steps: [
        "Open a conversation or a text document. In the preview header find the compact “− 100% +” group.",
        "The “−” and “+” buttons change zoom by 10 percentage points from 70% to 200%. Click the number to return to 100% immediately.",
        "Chat zoom and document zoom are stored separately: changing the document zoom does not shift the chat zoom. Values are kept between items and across restarts.",
        "When you change chat zoom, the first readable message stays in place. Images and PDF files use their own viewer buttons."
      ],
      note: "Text zoom is not a substitute for browser page zoom or the Windows system DPI setting.",
      keywords: ["zoom", "text size", "font", "70", "200", "100%", "document", "chat"]
    },
    projects: {
      title: "Projects",
      summary: "A project brings related chats, attachments, memory records and other materials together in one workspace.",
      steps: [
        "Open “Projects” and click “New project”. Enter a name and, optionally, a description, then save.",
        "Select a project in the left list. “Add items” opens a picker of archive materials; select the rows you need and confirm.",
        "To remove a material, select it in the project list and click “Unlink from project”. The item stays in the archive; only the link to this project is removed.",
        "The search field and the “Sources” and “LLM” filters help you find a project. The “No project” filter shows materials that belong to no project.",
        "Model suggestions open with “Suggestions”. Applying a link adds the item to the project but does not overwrite its name, description or manual exclusions."
      ],
      note: "Archiving a project hides it from working lists. External agent access to a project is enabled separately in “Settings” → “Connections and access”.",
      keywords: ["projects", "project", "links", "add", "unlink", "suggestions"]
    },
    library: {
      title: "Library",
      summary: "A library is a themed collection of materials. A regular library is filled manually; a dynamic library collects items by rules.",
      steps: [
        "Open “Library” and click “New library”. Choose “Regular” or “Dynamic”, enter a name and save.",
        "Add materials to a regular library with “Add materials” or through “Actions” → “Add to library”. “Remove from library” takes an item out.",
        "For a dynamic library, set rules: types, name, extension, source, model, project, size and dates. Matching items appear automatically.",
        "An item manually excluded from a dynamic library does not come back until you clear the exclusion with “Restore to selection”.",
        "The left column lists type categories and your libraries; “Unlinked files” shows files with no link to a chat."
      ],
      note: "Deleting a library removes only the collection and its links: the materials themselves stay in the archive. Agent access to a library is configured under “Connections and access”.",
      keywords: ["library", "collection", "dynamic", "regular", "rules", "exclusions", "unlinked files"]
    },
    memory: {
      title: "Memory",
      summary: "The “Memory” section stores long-term records and instructions from imported profiles.",
      steps: [
        "Open “Memory” and select a record or filter the list by source, model and category on the left.",
        "In the record preview you can assign a category: “About me”, “Preferences”, “AI instructions” or “Knowledge and experience”. A manual choice takes priority over an automatic one.",
        "“Edit” creates a working copy of the text. The original, edit history and incoming changes remain available in the preview.",
        "“Contradictions” starts an analysis with the selected model: it looks for possible disagreements and references to original sources. The owner edits the text of a disputed record.",
        "Memory records and instructions can be linked to a project or library through “Actions”; links do not change the original text."
      ],
      note: "Records and instructions are closed to external models by default. Access is opened with the “Model access” switch in the preview and still requires the connection permissions.",
      keywords: ["memory", "records", "instructions", "category", "contradictions", "original", "edit"]
    },
    missing: {
      title: "Dashes and missing files",
      summary: "A dash and a missing-original message mean different things: the first means the archive has no value for a field, the second means the export did not contain the file bytes.",
      steps: [
        "A dash “—” in a column or property means the archive did not receive that value from the source: for example, a conversation has no saved creation date, model, size or project.",
        "This is not an empty record or a display error. If the creation date is unknown, “Chats” shows “≈” based on the first known message; an exact date is never invented.",
        "“Original not saved” next to an attachment or “The original is unavailable” when opening means the reference exists, but the archive does not have the file bytes.",
        "Check the export: attachments may not have been included or may have been unavailable to the source. The archive does not download files from a provider or restore missing bytes by filename.",
        "In “Settings” → “Storage”, check “Links without a saved file” and run “Check archive files”. A damaged or missing saved file is restored from a verified backup."
      ],
      note: "If a file is not supported by the built-in preview, download the original and open it in a suitable application.",
      keywords: ["dash", "—", "missing", "link", "without file", "original not saved", "unavailable", "≈"]
    },
    archive: {
      title: "Archive and removing from active items",
      summary: "The “Archive” section keeps items removed from ordinary lists. You can restore them or remove them from active records while preserving the original.",
      steps: [
        "To remove a material from working lists, select it and choose “Move to archive”. Confirm: the item disappears from ordinary sections, but its content and links are kept.",
        "In “Archive”, select an item and click “Restore” or “Return to list”. For a chat, model access remains off after restoration until you allow it separately.",
        "“Delete from active” is available for chats, memory and files. The record stays in the archive marked as deleted; importing it again does not return it to active items.",
        "For an archived item the owner can issue a one-time permit: choose a connection and a duration, click “Issue permit” and pass the identifier separately from the key. The permit is valid for one request."
      ],
      note: "Archived items are hidden from ordinary search, attachments and agent reads. Archiving a project or library also hides them from an assigned agent.",
      keywords: ["archive", "archived", "restore", "delete from active", "one-time access", "permit"]
    },
    journal: {
      title: "Journal and its width",
      summary: "The journal on the right of “Settings” shows active problems and the history of events, imports, conflicts and owner actions.",
      steps: [
        "Open “Settings”: the journal is on the right. Active problems with a cause and a possible action are at the top, followed by event history.",
        "The “All / Important / Critical” filter changes which history entries are shown. “Refresh”, “Copy” and “Save to file” help you share information without retyping it.",
        "Drag the left edge of the journal with the mouse, or focus it and use the ← and → keys. The width can be set from 280 to 2000 pixels.",
        "The collapse button shrinks the journal to a narrow strip and restores the chosen width when expanded. In a narrow window the displayed width is temporarily limited, but the saved value is kept.",
        "The “Go to section” button on an event opens the relevant settings or task area. The journal is not a replacement for a backup."
      ],
      note: "The journal width is stored in the interface settings and moves with the working folder. Values above the former 640-pixel limit are supported.",
      keywords: ["journal", "width", "history", "problems", "events", "filter", "640", "2000", "280"]
    },
    conflicts: {
      title: "Import conflicts",
      summary: "A conflict appears when the same item arrives in a new version, but the archive cannot safely choose the text automatically.",
      steps: [
        "Open “Settings” → “Import and collection” → “Original exports”, or click “Open conflicts” in the journal or in an import result.",
        "Find the disputed record and click “Compare”. The archive shows the current version, the incoming source version and, when available, the previous original.",
        "If a chat or record was edited manually, read the differences and choose “Keep current” or “Accept incoming”. You can edit “Merged text” and click “Save merge”.",
        "If the source does not allow reliable matching, “Keep in original” is available: the record is not inserted automatically and the file stays in originals.",
        "A decision cannot be reopened: stale version numbers are rejected. A missing record in a new package never deletes anything."
      ],
      note: "A new version is accepted automatically only when its date is reliably newer and there are no manual edits. With an equal or unknown date the archive asks you to decide. You can select several conflicts and apply one decision to all selected records — the archive asks for confirmation first, and stale merge drafts are skipped with their own status.",
      keywords: ["conflict", "compare", "version", "accept", "keep", "merge", "import"]
    },
    backup: {
      title: "Backup and restore",
      summary: "A backup contains a database dump, original files listed in a manifest, verifiable settings and checksums. Backup is optional, but it protects against disk loss and mistakes.",
      steps: [
        "Open “Settings” → “Backup”. Enable “Create backups automatically”, choose a folder on another physical drive, and set the interval and retention period.",
        "Click “Back up now” or “Save”. Interval 0 means manual mode only; retention of 0 days means keep forever. Old backups with an unknown composition are not deleted.",
        "For SFTP click “SFTP backup”, save the recovery key separately from the backups, and enter the server, folder, user, password and host key fingerprint in SHA256: format.",
        "To restore, click “Restore backup”, choose a local or SFTP-listed backup and a new empty folder. The archive verifies the dump and every original, then opens a separate storage.",
        "Restore never overwrites the current archive and disables old connections and model keys. After opening, check attachments, permissions and schedules."
      ],
      note: "API keys and DPAPI secrets are not included in a backup. Restoring on another computer requires the SFTP recovery key.",
      keywords: ["backup", "copy", "restore", "sftp", "schedule", "retention"]
    },
    storage: {
      title: "Moving storage",
      summary: "The archive working folder can be moved to another local or removable drive. The old folder remains a point of return.",
      steps: [
        "Open “Settings” → “Storage” and click “Change location”. Choose a separate empty folder on a local or removable drive.",
        "Click “Validate location”: the archive estimates the required space with a reserve, after which “Move archive” becomes available.",
        "Confirm the move. The archive finishes active tasks, stops PostgreSQL, copies the cluster, files and local settings, verifies checksums and checks the new database.",
        "After verification the new folder opens. If recording did not resume automatically, start the archive again with the same command or shortcut.",
        "To return to the previous folder state, open the same window and click “Return to previous folder”. New data stays in the current folder and is available when you switch back."
      ],
      note: "If the working drive is unavailable, close the application and start it with --storage-rollback; for a non-standard folder add the previous --data argument. Backup and SFTP folders are not replaced by a move.",
      keywords: ["move", "storage", "switch", "rollback", "disk", "folder"]
    },
    settings: {
      title: "Settings",
      summary: "Settings are grouped by category on the left, the selected form opens in the centre, and the event journal sits on the right.",
      steps: [
        "“General”: interface language, start tab, autostart, opening the archive on launch, problem notifications, archive browser and the “Run setup wizard” button.",
        "“Appearance”: theme, interface font, font size, list density, chat and document text size, code font. Changes apply immediately.",
        "“Storage”: current folder, data size, free space, original file verification, organisation wizard, search reindexing and moving.",
        "“Import and collection”: Codex log folder and import. “Backup”: copies, schedule and SFTP.",
        "“Language models”: connections, data and task permissions, limits and connection test. “Connections and access”: external agents, browser extension and local network.",
        "“Chat categories”, “Current tasks” and “About”: renaming categories, the LLM queue and schedules, version, build, change history and checking for updates in a folder."
      ],
      note: "Each form saves only its own fields. Unsaved edits in another category remain in that form until you switch or close the page.",
      keywords: ["settings", "general", "appearance", "storage", "backup", "language models", "categories", "about"]
    },
    access: {
      title: "Access and privacy",
      summary: "By default the archive listens only on 127.0.0.1 and does not send materials to models or the network. Access is granted separately and can be revoked.",
      steps: [
        "In “Settings” → “Connections and access”, open “Connections”. Create a separate connection for each agent or collector, choose its type, allowed collections and a write collection.",
        "The connection key is shown once. Copy it into the client settings; the archive stores only a hash. Do not give a model collector keys or personal files.",
        "For an agent, assign allowed projects and libraries in its connection. Access to a specific chat or material can be denied in “Actions” or in the preview, while an archive permit is issued for one request and a limited time.",
        "The “Model access” switch in the preview of a chat, memory record or instruction overrides collection permission. Profiles and collectors get no history-reading routes; an agent cannot edit or delete records.",
        "For access from another device on the local network, enable “Local network agent access”, choose a private IPv4 address and HTTPS port, restart the archive and pass the client the address, certificate fingerprint and key. After restoring a backup, old connections are disabled."
      ],
      note: "Enabling an LLM, sending excerpts and paid operations require owner action. The archive does not publish data or contact the cloud without your settings.",
      keywords: ["access", "privacy", "connections", "agent", "key", "collections", "https", "local network", "permissions"]
    },
    llm: {
      title: "Language models (LLM)",
      summary: "Models are optional. The archive works without them, and even a short excerpt is sent only after you choose a model and confirm.",
      steps: [
        "Open “Settings” → “Language models” and click “Connect model”. Enter a name, API type, base address, model identifier and API key.",
        "Select allowed collections, sources and data types, then tasks: search, chat categories, project and memory classification, memory analysis, image analysis or schedules.",
        "Set the context size, maximum reply, token limits and prices, then save. “Test connection” sends a trial request and counts against the connection limit.",
        "In “Search”, switch to “With LLM” and ask a question. Before sending, the archive shows the model, collections, data and maximum size; nothing is sent without confirmation.",
        "Jobs and suggestions are available in “Settings” → “Current tasks”, as well as in “Projects”, “Memory” and the organisation wizard. Applying suggestions never overwrites manual decisions."
      ],
      note: "Changing the connection, permissions or limits requires a new confirmation. If a job fails or is stopped, it pauses and can continue from the saved position.",
      keywords: ["llm", "model", "api", "key", "limit", "tokens", "search with llm", "schedule", "analysis"]
    },
    update: {
      title: "Updating",
      summary: "A new version is installed over the previous program under the same Windows user. The archive keeps your data and the previous program for a possible return.",
      steps: [
        "Create a backup and exit the archive through the tray icon. Make sure the old program is not running and the drives with the archive and previous installation are available.",
        "Run the new version installer under the same Windows user and keep the program folder unchanged. Check the proposed active data folder: if it is ambiguous, choose the existing archive folder.",
        "Free up space: a guide is at least four times the current data folder size plus 2 GiB on the data drive, plus space in TEMP and next to the program. Do not shut down the computer or run the archive in parallel.",
        "Wait for completion. The installer copies and verifies data, applies migrations to the copy, keeps the previous version and only then switches startup.",
        "Open the archive, check chats, attachments, settings and backups, then create a new backup. Never point the old program at the updated database."
      ],
      note: "Update checks are under “Settings” → “About”. The explicit button checks the chosen installer folder and remembers it; on first use you choose the folder. The same panel lets you voluntarily enable a local schedule (1–720 hours): a scheduled check only compares the version and records the result in the journal, without downloading or installing anything. The network channel stays off until a trusted HTTPS source is published and signing trust is configured; there is no automatic download or installation from the network. Run the installer manually; after an interruption, run the same installer again and do not delete markers or folders manually.",
      keywords: ["update", "installer", "version", "migration", "rollback", "0.9.0", "schedule", "journal", "network"]
    },
    diagnostics: {
      title: "Diagnostics",
      summary: "Archive health, the journal and file verification help you understand what happened without opening the database manually.",
      steps: [
        "The “Settings” icon in the left panel shows the health colour, and the bottom “Archive and task status” bar shows the number of active tasks and problems.",
        "In “Settings” → “About”, click “Status”. A window shows the version, current problems and the session failure log; the log can be copied or saved to a file.",
        "In “Settings” → “Storage”, click “Check archive files” to verify the checksums of originals. The result shows the number of checked, missing and damaged files.",
        "The journal on the right of “Settings” contains import events, conflicts, health changes and owner actions. Find an event, read its cause and suggested action, then click “Go to section”.",
        "If the database or service reports an error, restart the application through the tray. If the problem repeats, save the journal and status; do not delete folders or service files manually."
      ],
      note: "File verification and restore are not a substitute for a backup. Diagnostics never send data outside the computer.",
      keywords: ["diagnostics", "status", "journal", "check files", "error", "checksums", "version"]
    }
  }
};
