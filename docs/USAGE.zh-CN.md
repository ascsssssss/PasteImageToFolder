# 中文使用说明 · 图片直存（PasteImageToFolder）

**核心：在浏览器里复制图片，打开文件夹，按 Ctrl+V —— 图片直接变成那个文件夹里的文件。**

Windows 11 的资源管理器本身**不支持**把剪贴板里的位图粘贴成文件（实测：放入图片 → 聚焦文件夹 → Ctrl+V → 什么都没有，系统也不报错）。本程序用一个键盘钩子把这个能力补上。

---

## 一、你的操作流程

1. 浏览器里右键图片 →「复制图片」（jpg / png / webp / gif 都行）
2. 打开想放图的文件夹
3. 在该文件夹窗口上按 **Ctrl+V**
4. 文件夹里立刻出现 `img_20261229_153012_451.png`，右下角同时弹提示

> 回到**桌面**按 Ctrl+V，图片就存到桌面。

## 二、实测表现

- 按键到落盘约 **200 毫秒**
- 文件准确落在**当前这个文件夹**，不是固定的默认文件夹
- 剪贴板里是**文件**时按 Ctrl+V → 程序完全不插手，交给资源管理器正常粘贴
- 前台是 Photoshop / Chrome / IDE 等其它软件时 → 判定为非文件夹窗口，**不动作**
- 同一张图 8 秒内重复粘贴只存一次

## 三、托盘菜单

右键右下角蓝色文件夹图标：

| 菜单项 | 作用 |
| --- | --- |
| 保存文件夹：… | 兜底位置。只有窗口路径取不到时才落这里 |
| 打开保存文件夹 | 打开兜底文件夹 |
| **在文件夹里按 Ctrl+V 生成图片文件 ★** | 核心开关，默认开启 |
| 把剪贴板图片存到当前文件夹（手动） | 兜底按钮：万一钩子被安全软件拦了，点它一样能落盘 |
| 复制图片时立刻存到保存文件夹 | 可选，默认关闭；开了会与粘贴形成两份 |
| 按日期建子文件夹 | 自动分到 `2026-12-29\` 子目录 |
| 暂停监听 | 临时完全停用 |
| 开机自动启动 | 建议勾上 |
| 复制图片链接时自动下载原图 | 默认关闭；复制以 .gif/.webp 等结尾的地址时保存原始字节 |

## 四、边界与限制

- 存出来是 **PNG**（无损、保留透明）。剪贴板位图不含原始文件字节，所以复制来的 jpg/webp 无法还原成原文件；要原始字节请用「链接下载原图」。
- 部分网站禁止右键或用 canvas 保护图片，剪贴板里取不到内容。
- 键盘钩子可能被安全软件拦截：症状是按 Ctrl+V 没反应，把 exe 加白名单，或改用菜单里的手动项。
- `Win+Shift+S` 截图也会进剪贴板，因此在文件夹里粘贴时同样会被存一份。

## 五、配置文件

`%APPDATA%\ImageDropper\settings.ini`

| 键 | 默认 | 含义 |
| --- | --- | --- |
| `SaveFolder` | `%USERPROFILE%\Pictures\浏览器图片` | 兜底保存位置 |
| `PasteToFolder` | `1` | 文件夹里 Ctrl+V 生成文件 |
| `CopyOnCopy` | `0` | 复制瞬间也存一份 |
| `DateSubfolder` | `0` | 按日期建子目录 |
| `Paused` | `0` | 全部停用 |
| `AutoStart` | `0` | 开机自启 |
| `DownloadImageUrls` | `0` | 复制图片链接时下载原图 |
| `FilePrefix` | `img` | 文件名前缀 |

日志：同目录下 `debug.log`（仅记录「Ctrl+V 且有图」的事件，超过 256KB 自动重置）、`error.log`。

## 六、编译

```powershell
.\build.ps1                      # -> dist\PasteImageToFolder.exe
.\build.ps1 -OutDir out -NoTest  # 自定义输出目录、跳过自检
```

源码刻意用 **C# 5** 写成，系统自带的编译器即可，不需要 Visual Studio 或 .NET SDK：

```powershell
& "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" `
  /target:winexe /codepage:65001 /optimize+ `
  /out:"dist\PasteImageToFolder.exe" `
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Core.dll `
  src\PasteImageToFolder.cs
```

自检（不碰剪贴板，验证保存 / 去重 / 中文路径）：

```powershell
.\dist\PasteImageToFolder.exe --selftest
```

## 七、卸载

退出托盘程序 → 删除 exe → 删除 `%APPDATA%\ImageDropper` → 若开过自启，先在菜单里取消勾选。
