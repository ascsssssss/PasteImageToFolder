# PasteImageToFolder · 图片直存

> Copy an image in your browser, open a folder, press `Ctrl+V` — the image is now a PNG file in that folder.

A tiny Windows 11 tray utility (single C# file, ~1200 lines, no dependencies) that fills one specific hole:
**Windows 11 Explorer cannot paste a bitmap from the clipboard as a file.** Copy an image from Chrome / Edge / Firefox, press `Ctrl+V` in a folder window, and nothing happens — no file, no error. This program makes that keystroke work.

[中文完整说明 →](docs/USAGE.zh-CN.md)

---

## Why

Verified on Windows 11: put a bitmap on the clipboard → focus an Explorer folder window → send `Ctrl+V` → the folder stays empty. Windows removed the old "paste bitmap as file" behaviour, and no browser can work around it.

So the workaround is a global keyboard hook that only *watches* and then writes the file itself.

## How it works

```
Chrome/Edge  ──"Copy image"──▶  Clipboard (PNG stream + DIB)
                                      │
Explorer folder窗口 ──Ctrl+V──▶ WH_KEYBOARD_LL hook (foreground class check)
                                      │  never swallows the key
                                      ▼
                              400 ms UI timer → resolve folder path → write PNG
```

- Hook callback does **only** cheap checks (`GetForegroundWindow` + `GetClassName` + clipboard format availability) and hands off immediately, so it never trips the OS low-level-hook timeout and never adds typing latency.
- The keystroke is **not** swallowed: `Ctrl+V` is still delivered to the system. The program merely saves a file alongside.
- Only acts when the foreground window is a real folder window (`CabinetWClass` / `ExploreWClass`) or the desktop (`Progman` / `WorkerW`). Any other app in front (Photoshop, browser, IDE…) → it does nothing.
- Clipboard holding **files** (`CF_HDROP`) is always left to Explorer; the program never interferes with normal paste.

## Features

| | |
| --- | --- |
| `Ctrl+V` in any folder → PNG file in **that** folder | core feature |
| `Ctrl+V` on the desktop → PNG on the desktop | core feature |
| End-to-end latency | ~200 ms |
| Duplicate suppression | same MD5 within 8 s saved once |
| Name collisions | auto ` (1)`, ` (2)` |
| Optional: save instantly when copying (fixed folder) | menu toggle, off by default |
| Optional: date subfolders (`2026-12-29\`) | menu toggle |
| Optional: copy an image **URL** → download original bytes (keeps gif/webp) | menu toggle, off by default |
| Pause, autostart, manual fallback button | tray menu |
| Single instance, no admin rights, no network calls (except the opt-in URL download) | |

## Quick start

```powershell
# build (uses the compiler that ships with Windows, no Visual Studio needed)
.\build.ps1

# run
.\dist\PasteImageToFolder.exe
```

Or grab the artifact from the `build` GitHub Actions workflow.

Double-click the exe once per boot (or tick **开机自动启动 / autostart** in the tray menu), then:

1. Right-click any image in the browser → **Copy image**
2. Open a folder, press `Ctrl+V`
3. `img_20261229_153012_451.png` appears — plus a tray notification

Tray menu (right-click the blue folder icon):

- 保存文件夹 / fallback save folder
- **在文件夹里按 Ctrl+V 生成图片文件** — core toggle
- 把剪贴板图片存到当前文件夹（手动） — manual fallback if a security product blocks the hook
- 复制图片时立刻存到保存文件夹 — save-on-copy (off by default)
- 按日期建子文件夹 — date subfolders
- 暂停监听 / 开机自动启动 / 复制图片链接时自动下载原图
- 使用说明 / 退出

Config lives in `%APPDATA%\ImageDropper\settings.ini`; `debug.log` and `error.log` sit next to it.

## Configuration

| key | default | meaning |
| --- | --- | --- |
| `SaveFolder` | `%USERPROFILE%\Pictures\浏览器图片` | fallback destination |
| `PasteToFolder` | `1` | `Ctrl+V` in a folder writes a file |
| `CopyOnCopy` | `0` | also save the moment an image is copied |
| `DateSubfolder` | `0` | write into a `yyyy-MM-dd` subfolder |
| `Paused` | `0` | disable everything |
| `AutoStart` | `0` | run at logon |
| `DownloadImageUrls` | `0` | when the clipboard holds an image URL, download the original |
| `FilePrefix` | `img` | file name prefix |

## Known limits

- Output is **PNG** (lossless, alpha kept). A clipboard bitmap carries no original file bytes, so a copied JPG/WebP cannot be restored byte-for-byte — use the URL option if you need original bytes.
- Some sites block right-click / protect images with canvas; the clipboard then gets nothing and there is nothing to save.
- Keyboard hooks can be blocked by aggressive security software. Symptom: nothing happens on `Ctrl+V`. Fix: whitelist the exe, or use the manual menu entry.
- `Win+Shift+S` screenshots land on the clipboard too, so they will also be saved if you paste in a folder.

## Build details

`src/PasteImageToFolder.cs` is deliberately written in **C# 5** so the compiler shipped with every Windows install works:

```powershell
& "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" `
  /target:winexe /codepage:65001 /optimize+ /platform:anycpu `
  /out:"dist\PasteImageToFolder.exe" `
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Core.dll `
  src\PasteImageToFolder.cs
```

Self-test (does not touch the clipboard):

```powershell
.\dist\PasteImageToFolder.exe --selftest
```

## License

MIT — see [LICENSE](LICENSE).
