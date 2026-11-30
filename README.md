# DeskCat 桌喵

<p align="center">
  <img src="website/assets/deskcat.png" alt="" width="96"><br>
  <img src="website/assets/logo.png" alt="DeskCat 桌喵" width="280">
</p>

<p align="center"><strong>打造极简桌面的工具</strong><br>让每一张壁纸，都成为风景</p>

DeskCat（桌喵）是一款面向 **Windows 11** 的本地桌面工具，使用原生 WPF / .NET 10 编写，不嵌入 WebView，也不需要管理员权限。

它主要做两件事：

- 🖼️ **壁纸轮换**：从你指定的本地文件夹中挑选图片，轮换桌面壁纸
- 🧭 **桌面 Dock**：把常用应用、文件和文件夹放在桌面底部，随时唤出

产品名称为 **DeskCat**，主程序是 `DeskCat.exe`。项目与设置目录仍沿用 **DeskCraft**：配置、收纳箱等内容保存在 `%LOCALAPPDATA%\DeskCraft`。

## ✨ 功能概览

### 壁纸

- 选择一个本地图片文件夹，仅扫描当前目录中的 JPG、JPEG、PNG、BMP（不扫描子文件夹）
- 一轮内优先使用尚未出现过的图片，尽量避免连续重复
- 可切换上一张 / 下一张；也可以点击桌面两侧的猫咪按钮换图
- 所有显示器使用同一张壁纸，显示方式为「填充」
- 不会修改或删除原始图片文件
- 未配置文件夹时，会把内置的三张风景图复制到 `%LOCALAPPDATA%\DeskCraft\Wallpapers` 作为默认目录（不覆盖已有文件）

### 桌面 Dock

- 默认自动隐藏：把鼠标移到主屏幕底部中央即可唤出
- 也可在 Dock 页选择始终显示或完全隐藏，并调节高度、图标大小、悬停放大和透明度
- 在 Dock 页添加应用、文件或文件夹；单击启动程序，或切回最近使用的窗口
- 可按使用习惯分组、拖动排序；入口较多时支持翻页
- 每页首位是 DeskCat 自身入口（打开主窗口），末位是「收纳箱」
- 把文件拖进收纳箱会创建快捷方式，不移动或复制原文件；收纳箱内容位于 `%LOCALAPPDATA%\DeskCraft\Collection`

### 桌面与任务栏

- 托盘菜单一键隐藏或显示全部桌面图标
- 任务栏支持始终显示、自动隐藏、完全隐藏，并提供恢复入口
- Dock 与任务栏不能同时处于完全隐藏

### 其他

- 亮色、暗色或跟随系统主题
- 可设置登录时自启动（首次正常启动默认会注册当前用户的登录启动项）
- 设置页支持导出 / 导入 JSON 配置
- Dock 右侧可显示日期时间；天气默认关闭，开启后通过 Open-Meteo 查询（可使用系统定位或手动城市）
- 单实例运行：重复启动会打开已有窗口

暂不支持全局快捷键、壁纸子文件夹扫描或动态壁纸。更细致的 Dock 说明见 [docs/Dock.md](docs/Dock.md)。

## 💻 运行环境

- Windows 11 x64（当前提供的便携包为 win-x64 自包含版本）
- 运行便携版时无需另外安装 .NET，也不需要安装程序或管理员权限

## 📥 安装

DeskCat 以 **便携压缩包** 发布，没有安装程序。

1. 获取 `DeskCat-windows-x64.zip`（可在配套网页 `website/` 中下载，或按下方说明自行构建）
2. 将整个压缩包解压到一个固定位置。解压后应出现总文件夹 `DeskCat-windows-x64`，而不是一堆散落的文件
3. 打开该文件夹，双击 `DeskCat.exe` 即可使用
4. 请保留同目录中的全部配套文件（运行库、图标、壁纸等），不要只单独复制 exe

若要卸载：先在设置中关闭登录自启动，再从托盘菜单选择「退出」，然后删除解压出来的文件夹即可。移动文件夹后，请在新位置启动一次，并重新开启登录自启动以更新路径。

> 本仓库不包含体积约 87 MB 的便携压缩包，以免超过 GitHub 单文件 100 MB 的限制。

## 🚀 使用说明

### 第一次打开

普通启动会打开主窗口。选择壁纸文件夹后，点击「下一张壁纸」即可首次应用到桌面。若是登录自启动（带 `--startup` 参数），应用会切换一次壁纸并驻留在通知区域，不弹出主窗口。

### 关闭窗口不会退出

关闭主窗口后，DeskCat 会继续留在右下角通知区域。右键猫咪图标，可以切换桌面图标、切换壁纸、打开设置，或选择「退出」以完全退出。如果图标被收进折叠区域，可在 Windows 任务栏设置中把它显示出来。

退出应用后，会保留当前的桌面图标状态和壁纸。

### 使用 Dock

鼠标移到主屏底部中央即可唤出 Dock（默认自动隐藏）。点击图标打开应用或切回已有窗口；右键可选择指定窗口、添加到收纳箱或移除入口。在 Dock 设置页可以新建分组、调整外观，以及添加应用、文件或文件夹。

### 桌面与任务栏

在「桌面与任务栏」页可以控制桌面图标显示，以及任务栏的三种模式。始终显示和自动隐藏对应 Windows 系统设置；完全隐藏由 DeskCat 在运行期间维持，正常退出时会恢复进入完全隐藏前的自动隐藏状态。恢复入口位于本页、托盘菜单，以及 Dock 相关右键菜单。

若异常退出导致任务栏未恢复，可通过任务管理器重启「Windows 资源管理器」来找回任务栏。

## ❓ 常见问题

**下载后如何运行？**  
将整个 ZIP 解压到固定文件夹，进入 `DeskCat-windows-x64`，双击 `DeskCat.exe`。请保留同目录里的组件、图标和壁纸。

**关闭主窗口后，怎样退出？**  
DeskCat 会驻留在右下角通知区域。右键猫咪图标，选择「退出」。

**Dock 会一直占用桌面吗？**  
默认自动隐藏，移到主屏底部中央即可唤出。也可以在 Dock 页选择始终显示或完全隐藏，并调节大小、透明度和悬停放大效果。

**如何恢复 Windows 任务栏？**  
在「桌面与任务栏」页点击「恢复任务栏」，也可以使用托盘菜单中的恢复入口。

**会占用多少内存？**  
关闭主窗口、驻留在通知区域时，任务管理器中大约显示 60 MB 内存。这是便携版在开发用电脑上的一次实测，不同电脑上可能会有差异。

## 🛠️ 从源码构建

开发需要 Windows 11 和 **.NET 10 SDK**。仅安装 .NET Runtime 无法构建。

运行开发版本：

```powershell
dotnet run --project DeskCraft.csproj
```

生成无需另外安装 .NET 的 Windows x64 自包含便携版：

```powershell
dotnet publish DeskCraft.csproj -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o artifacts\DeskCraft-win-x64
```

发布结果位于 `artifacts\DeskCraft-win-x64`。必须保留该目录中的全部配套文件，再按需打包；打包时请让压缩包解压后出现一个总文件夹（例如 `DeskCat-windows-x64`）。

ARM64 设备可将 `-r win-x64` 改为 `win-arm64`。不要启用裁剪（trimming）或单文件打包，以免影响 WPF 和 COM 的兼容性。

启动新版本前，请先从托盘退出正在运行的 DeskCat，避免单实例机制把启动请求交给旧进程。

## 📁 本地数据

- 配置位于 `%LOCALAPPDATA%\DeskCraft\settings.json`
- 收纳箱快捷方式位于 `%LOCALAPPDATA%\DeskCraft\Collection`
- 默认壁纸目录位于 `%LOCALAPPDATA%\DeskCraft\Wallpapers`
- 异常日志位于同目录的 `errors.log`（仅保存在本机）
- 登录自启动写入当前用户的 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\DeskCraft`，不创建系统服务或计划任务

导入配置时不会自动迁移原始壁纸、应用、收纳箱文件，也不会更改 Windows 自启动或任务栏状态；在另一台电脑上，部分路径可能需要重新指定。

## 🌐 配套网页

介绍页源码在 [`website/`](website/) 目录。可在本地直接打开 `website/index.html` 查看产品介绍、界面截图与下载入口。

## 🧩 技术说明

使用 C#、.NET 10、WPF，以及 Windows Shell / COM 接口。不使用 WebView，运行不需要管理员权限。更详细的实现说明可参考源码中的 `Services/` 与 [docs/Dock.md](docs/Dock.md)。
