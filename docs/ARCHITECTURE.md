# LumeShot 改造架构与分阶段实施计划（基于 Greenshot 1.4 Light）

> **对应需求**：[PRD.md](file:///d:/_pro/lumeshot/docs/PRD.md)  
> **上游基座**：`greenshot/greenshot` (`main`, v1.4) Light 精简版

---

## 1. 基座裁剪与工程重构方案

从 `greenshot/greenshot` `main` 分支仅引入**最小核心子集**到 `d:\_pro\lumeshot`（不引入任何企业插件、C++ Proxy、MCP、BrowserExtension、Installer）：

```text
lumeshot/
├── docs/
│   ├── PRD.md
│   └── ARCHITECTURE.md
└── src/
    ├── LumeShot.sln
    ├── Directory.Build.props            # 统一 Light 构型 + net480 ReferenceAssemblies（无需安装 4.8 Targeting Pack）
    ├── Greenshot.Base/                  # 保留：DirectX WGC 抓屏、HDR 色调映射、INI 配置、WPF 主题与基础控件
    │   └── Wpf/
    │       ├── ThemeManager.cs          # 改造：Plain Frame 黑白单色毛玻璃调色板（零系统强调色污染）
    │       ├── WindowFrameTheme.cs      # 升级：开启 Win11 DWMWA_SYSTEMBACKDROP_TYPE (Acrylic) + 圆角
    │       └── Styles/*.xaml            # 焕新：顶部高光渐变描边、分段胶囊、3px 细滑块、毛玻璃菜单
    └── LumeShot/                        # 原 src/Greenshot（Light 精简版深度改造）
        ├── Capturing/
        │   ├── Views/CaptureWindow.xaml # 保留 Greenshot 原生 Zoomer/Ruler/Crosshair，升级为「选区停留+8锚点微调+原地标注」
        │   ├── Overlays/
        │   │   └── ColorPickerOverlay.cs# 新增：集成在放大镜/光标旁，支持 C 复制 & Shift 切换 HEX/RGB/HSL
        │   └── Tools/                   # 保留 RegionCaptureTool / WindowCaptureTool，取消松手即退改为进入编辑态
        ├── Annotation/                  # 新增：纯 WPF 矢量标注引擎（CaptureWindow 与 PinWindow 共享！）
        │   ├── AnnotationItem.cs        # 7 类矢量实体：Rect / Ellipse / Arrow / Line / Freehand / Obfuscate(Mosaic/Blur) / Text
        │   ├── AnnotationCanvas.cs      # 矢量渲染、选中命中检测、控制点拖拽、IME 文本内联编辑、Undo/Redo 命令栈
        │   ├── AnnotationRenderer.cs    # 高精度位图合成导出（含马赛克/高斯模糊实时采样与抗锯齿渲染）
        │   └── FloatingToolbar.xaml     # Plain Frame 风格单色毛玻璃浮动工具栏 + 二级属性胶囊
        ├── Pin/                         # 基于原 Viewer/ 深度升级的全能贴图模块
        │   ├── PinManager.cs            # 多贴图生命周期管理、Shift+F3 显隐全部、关闭恢复栈、Ctrl+Shift+T 穿透总控
        │   ├── PinWindow.xaml           # 无框置顶贴图窗：滚轮缩放、Ctrl+滚轮透明、鼠标穿透、内嵌 AnnotationCanvas 二次标注
        │   └── TextNoteRenderer.cs      # 剪贴板纯文本 -> Plain Frame 单色毛玻璃便签卡片渲染器
        ├── Settings/
        │   └── Views/LumeShotSettingsWindow.xaml # 全新 4-Tab Plain Frame 极简中文设置卡（替代原 10+ Tab 繁杂设置窗）
        ├── Shell/
        │   ├── CinemaOsdWindow.xaml     # 纯文字无框角落 OSD（零抢焦透明穿透，Plain Frame 风格）
        │   └── TrayMenu                 # 精简中文单色毛玻璃托盘右键菜单 + 左键唤出面板
        └── Resources/
            └── icon.ico                 # LumeShot 暗曜石钛金属折带取景框图标
```

> **关于 `Greenshot.Editor` 的处理**：按需求彻底弃用旧 WinForms 大编辑器窗口。基座导入阶段先移除 `ImageEditorForm` 全部菜单/目的地入口，仅检查是否有纯编解码/基础工具类（如 `WicFileFormatHandler`）需要迁入或轻量保留，随后把整个 WinForms 编辑器窗口彻底剥离，保证产物体积精简且界面风格 100% 现代 WPF 统一。

---

## 2. 编译环境适配说明（零额外安装）

Greenshot 1.4 的核心库目标框架为 `net480`（`.NET Framework 4.8`）。本机已安装 `.NET 10.0.303 SDK`，但未安装 4.8 Developer Pack。通过在 `Directory.Build.props` 中引入官方 NuGet 包：
```xml
<PackageReference Include="Microsoft.NETFramework.ReferenceAssemblies.net48" Version="1.0.3" PrivateAssets="all" />
```
即可直接使用本机 `dotnet build` 一键编译运行 `net480` WPF 应用，且生成程序直接跑在 Windows 11 系统自带的 .NET Framework 4.8 运行时上，**零额外运行时分发包**，绿色便携单目录即可运行！

---

## 3. 分阶段实施路线图（M1 → M5）

| 里程碑 | 核心工作 | 阶段可验收成果 |
| :--- | :--- | :--- |
| **M1：基座导入、编译跑通与去冗余改名** | 导入 Greenshot 1.4 Light 核心源码到 `d:\_pro\lumeshot`，配置 `net48` ReferenceAssemblies 跑通编译；改名 **LumeShot**、替换钛金属图标、移除欢迎页/更新检查/企业冗余/旧 WinForms 编辑器入口；默认开启 DirectX HDR 抓屏、中文语言、绿色便携 `lumeshot.ini`、默认 Snipaste 快捷键（`F1`/`Alt+F1`/`F3`）与二次双击唤起面板 | 双击 `LumeShot.exe` 秒开无报错，右下角托盘菜单稳定可用，按 `F1` 可见 Greenshot 原生放大镜/标尺/窗口吸附，按 `Alt+F1` 可无打扰直截 HDR 屏幕 |
| **M2：Plain Frame 单色毛玻璃换肤与极简设置面板** | 重写 `ThemePalette` / `Styles/*.xaml`（零系统强调色、顶部高光渐变描边、毛玻璃 Acrylic 托盘菜单）；构建 4-Tab Plain Frame 极简中文设置卡（44px 滑动下划线、主题/通透度/HDR/快捷键录制/开机自启）与纯文字无框 Cinema OSD | 设置面板、托盘右键菜单、OSD 全部呈现与 `Plain Frame` 一致的极简黑白单色毛玻璃质感 |
| **M3：截屏原地流 + 共享 WPF 矢量标注引擎** | 改造 `CaptureWindow` 拉框松手不退出，支持 8 锚点缩放 + 1px 方向键微调 + 右键逐级退回；新增放大镜取色器（`C`/`Shift`）；开发纯 WPF `AnnotationCanvas`（7 类矢量工具 + 实时马赛克/高斯模糊 + IME 文本内联编辑 + 二次选中拖拽/缩放/改字/删除 + Undo/Redo）与 Plain Frame 浮动工具栏 | `F1` 截屏实现完整 Snipaste 原地流，原地画完可二次修改并双击/回车直接进剪贴板或 `Ctrl+S` 另存 |
| **M4：全能 `F3` 贴图置顶（升级自 `ViewerWindow`）** | 实现 `PinManager` 与升级版 `PinWindow`：截图按 `F3` 携矢量层贴图、剪贴板图片/文件贴图、剪贴板纯文本变单色毛玻璃便签；补齐滚轮缩放、`Ctrl+滚轮` 透明、鼠标穿透（`Ctrl+Shift+T` 解除）、双击/`Esc` 关闭与 `Ctrl+Shift+F3` 恢复、`Shift+F3` 一键显隐；贴图内按 `Space` 呼出同款浮动工具栏二次标注 | `F3` 全能贴图体验闭环，日常对照、便签、穿透与贴图二次标注全部丝滑可用 |
| **M5：便携打包与细节打磨** | 清理未用资源与残留英文文案、核对多屏异构 DPI 与 HDR 场景边界（选区边缘对齐、高倍缩放像素清晰、贴图跨屏移动、空载内存优化）、输出一键便携打包脚本 | 绿色便携、稳定顺手的 **LumeShot V1.0** 最终版 |
