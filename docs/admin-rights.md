# PitStop and admin rights

Written for version 0.3.2. **The owner picked option B on 2026-12-13. It is in version 0.3.3** (see "What 0.3.3 does").

## When PitStop asks for admin rights

PitStop normally runs without them. It asks Windows for a Yes for two jobs only:

1. Switching startup apps on or off for **everyone on this PC**.
2. Removing the **Windows leftovers** you ticked, with Windows' own cleaner.

After your Yes, a second copy of PitStop does that one job and closes.

(Removing an app can also show a Windows prompt. That one comes from the app's own uninstaller.)

## What got safer in 0.3.2

| Before | Now |
|---|---|
| The job was written to a file that any program could change before the admin copy read it. | The whole job is on the admin copy's command line. No file. |
| The admin copy wrote its answer to a file, in a folder any program can change. A planted link could make it overwrite another file. | PitStop's own code in the admin copy writes no files. (.NET can still be told to: see gap 2.) It answers with a number (see the list at the end). |
| Extra or odd instructions were mostly ignored. | Anything unknown, repeated, too long or odd is refused, and nothing is changed. |
| Windows' cleaner was started with whatever folder settings (like `TEMP`) your account had. A bad program could point them at other folders. | PitStop fills those in itself, from places only admins can change. |
| PitStop asked for admin rights without checking how your account starts programs. A bad program could have put itself in between. | PitStop looks first, and doesn't ask if something changed that. (A change in the split second after looking isn't caught.) |
| The `DOTNET_STARTUP_HOOKS` variable could load another program's code into the admin copy. | Switched off. Tested on the release build. |

## What is still open

Both need a **bad program already running in your Windows account**. Neither lets anyone in from outside.

**1. Swapped files.** "Install for me only" puts PitStop in a folder inside your account, and any program you run can change files there. A bad program could swap one of PitStop's files and wait. The next time you click Yes for PitStop, its code would run with admin rights.

**2. .NET developer variables.** .NET, which PitStop is built with, has settings meant for developers (`CORECLR_ENABLE_PROFILING`, `CORECLR_PROFILER`, `CORECLR_PROFILER_PATH`) that load extra code into a .NET program before the program itself starts. A bad program can save them in your account's settings. Microsoft's documentation lists no way for an app to refuse them, so PitStop can't switch this off the way it did for startup hooks. A similar setting (`DOTNET_GCPath`) can load a different .NET part.

Other variables make .NET write a log file before PitStop starts (`DOTNET_EnableEventPipe` with `DOTNET_EventPipeOutputPath`, `COREHOST_TRACE` with `COREHOST_TRACEFILE`). Tested without admin rights on 0.3.2: they overwrite or add to the file they name. With admin rights that could be a Windows file.

Security researchers have shown the profiler trick working against other .NET programs that run with admin rights. None of this has been tried on PitStop **with admin rights**, because that needs a real admin prompt.

A bad program that is already in your account can also do harm without PitStop, for example by showing its own fake prompt. These gaps make its next step easier. They don't open the first door.

## What 0.3.3 does

The installer now recommends **For everyone on this PC**. PitStop then goes in Program Files, where changing its files needs admin rights. That closes gap 1 for those installs. (An "everyone" install that was put in another folder earlier stays there, so gap 1 can stay open for it.) "Just for me" is still there for people without the admin password, and gap 1 stays open for them. Gap 2 stays open for both.

An old "just for me" copy moves over by itself. The installer has admin rights, so it stays out of that job: it starts the new PitStop as the normal user, and that copy removes the old one with the old one's own uninstaller. The undo history, settings and "start with Windows" are kept. If the old copy was once installed with "Run as administrator", its uninstaller asks Windows for admin rights itself; saying No is fine and leaves the old copy there.

Uninstalling an "everyone" copy does run with admin rights and removes the screen's cache in your account. It refuses to follow a folder link there. A change in the split second after looking isn't caught.

## The options

| Option | Closes swapped files? | Closes .NET developer variables? | Cost |
|---|---|---|---|
| **A. Leave it as it is** | No | No | None. |
| **B. Install for everyone, in Program Files** | Yes, for PitStop's own files: changing them there needs admin rights | No | Windows asks for a Yes on every install and update. People without the admin password can't install it. Copies already installed "just for me" have to be moved. |
| **C. Let Windows' own signed tools do the admin jobs** | Yes: the program that gets admin rights is Microsoft's, not ours | Yes: those tools don't use .NET | The prompt would name a Windows tool instead of PitStop, which is harder to understand. Cleaning needs several steps, so possibly several prompts. Passing app names to those tools safely takes care. |
| **D. A small separate helper in a protected folder** | Yes, if only the helper ever gets admin rights | Only if the helper is made without .NET | The most work: a second program to write, test and keep up to date. It needs one Yes when it is installed. |

## Recommendation

- **For 0.3.2: A.** The jobs are now checked strictly and share no files. Changing how PitStop installs deserves its own version and its own testing.
- **Next: B.** It is mostly an installer change and closes the easier of the two gaps. "Just me" can stay for people who can't give admin rights, with one honest line about the difference.
- **Later, only if many people use PitStop: D**, made without .NET. It closes both gaps and the prompt still says PitStop.
- **Not C.** A prompt that doesn't mention PitStop teaches people to click Yes to things they don't recognise.

Signing PitStop with a paid certificate is a separate question. It would put a name on the prompt. It would not close either gap by itself, because Windows checks the signature of the program being started, not of every file it loads.

## What the admin copy's numbers mean

| Number | Meaning | Anything changed? |
|---|---|---|
| 0 | Done | Yes |
| 101 | The job is too long | No |
| 102 | The job can't be read | No |
| 103 | It has an extra part PitStop doesn't know | No |
| 104 | Not one of the two jobs | No |
| 105 | Nothing to do | No |
| 106 | Something that isn't on PitStop's list | No |
| 107 | The same thing twice | No |
| 108 | An app name that is empty, too long or has hidden characters | No |
| 109 | An on/off switch of the wrong size | No |
| 110 | Windows didn't give admin rights | No |
| 120 | A startup switch couldn't be changed | Maybe some. PitStop looks again and records what really changed. |
| 121 | Windows' cleaner isn't on this PC | No |
| 122 | Windows' cleaner didn't start | No |
| 123 | Windows' cleaner took more than 45 minutes | Maybe |
| 124 | Windows' cleaner ran into a problem | Maybe |
| 199, or any other | It stopped before it could say | Maybe |

## Where the facts come from

- Microsoft Learn: ".NET runtime configuration options for debugging and profiling" (no app setting exists for the profiler) and the WebView2 `CreateAsync` page.
- The .NET 10 source code, for startup hooks and `DOTNET_GCPath`.
- MITRE ATT&CK T1574.012 "COR_PROFILER", for the same trick used on other programs.
- Raymond Chen, "What is the command line length limit?": about 2,048 characters this way, so PitStop stops at 1,800.
