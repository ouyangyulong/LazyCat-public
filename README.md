# 慵懒的猫（LazyCat）万能阅读器

<p align="center">
  <img src="assets/readme/welcome-light.png" width="48%" alt="慵懒的猫欢迎页，浅色主题">
  <img src="assets/readme/welcome-dark.png" width="48%" alt="慵懒的猫欢迎页，深色主题">
</p>

## 说明

慵懒的猫 · 万能阅读器

这是我使用 Codex 制做的第一款桌面应用。
想法源于自己使用的一款 Windows 桌面看图应用 MangaMeeya CE，这款软件早就停止更新了，现有版本经常遇到闪退，读取失败，图片无法解析等各种难题。所以就 Vibe Coding 出这样一个类似的东西。算是致敬和复刻吧。
基础功能耗时三个星期完成，之后修各种 bug 花了四个星期。但我敢肯定还有我没注意到的地方，而且我也只有一台电脑，没办法做大规模的平台测试。大家发现了问题及时反馈，我陆续解决。
现在不止能看图，还能看书、看文档、听音乐、看视频等。音频视频主要取决于电脑的配置和解码，想要有更好的体验还是推荐安装视频播放器。
如果你和我一样，电脑除了玩游戏之外不想安装其他软件，偶尔还有看书听音乐的需求，我推荐尝试一下。

## 支持的文件格式

| 类别 | 文件格式 |
| --- | --- |
| 图片 | JPG、JPEG、PNG、BMP、WEBP、GIF、AVIF、TIF、TIFF、HEIC、HEIF、JXR、WDP、HDP、ICO、APNG、AVIFS |
| 文档 | PDF、TXT、MD、DOCX、XLSX、PPTX、CSV |
| 电子书 | EPUB、MOBI、AZW3（无 DRM） |
| 压缩包 | ZIP、CBZ、RAR、CBR、7Z、CB7、TAR、CBT |
| 音频 | MP3、WAV、FLAC、AAC、M4A、M4B、OGG、OGA、OPUS、WMA、AIFF、AIF、AIFC、CAF、APE、WV、AC3、MKA |
| 视频 | MOV、MP4、M4V、AVI、MKV、WEBM、MPG、MPEG、TS、MTS、M2TS、WMV、FLV、3GP、MXF、VOB、OGV |

音频和视频的实际播放能力取决于操作系统和文件编码。

## 从源码运行

需要 .NET 10 SDK。

- macOS：运行 `./run-mac.command`。
- Windows：在 PowerShell 中运行 `.\run.ps1`。电子书的网页视图需要可用的 WebView2 Runtime。

也可运行 `dotnet build LazyCat.sln -c Release` 构建主程序。核心、单实例、桌面和 EPUB 检查位于 `tests/`。Mac 应用打包使用 `scripts/package-mac.sh`，需要 macOS 系统工具。Windows 自包含构建命令见 [Windows 回归工作流](.github/workflows/windows-regression.yml)。

## 下载

- macOS Apple Silicon 预览版，需 macOS 14 或更新版本。[下载 DMG](https://github.com/ouyangyulong/LazyCat-public/releases/download/v1.0.0-mac-preview.1/LazyCat-v1.0.0-macos-arm64.dmg)
- Windows x64 完整便携版，内置 .NET 10 和 WebView2。[下载完整 ZIP](https://github.com/ouyangyulong/LazyCat-public/releases/download/v1.0.0-windows-beta.1/LazyCat-Windows-x64-beta.zip)
- Windows x64 精简便携版，需预装 .NET 10 Runtime（x64）和 WebView2 Evergreen Runtime。[下载精简 ZIP](https://github.com/ouyangyulong/LazyCat-public/releases/download/v1.0.0-windows-beta.1/LazyCat-Windows-x64-slim.zip)

各安装包的 SHA-256 校验文件见 [Releases](https://github.com/ouyangyulong/LazyCat-public/releases)。

## 许可证

LazyCat 自有代码采用 [PolyForm Noncommercial 1.0.0](LICENSE)。第三方组件保留各自的许可和版权声明，见 [第三方组件](THIRD_PARTY_NOTICES.md)。

## 期待您的支持和鼓励

<p align="center">
  <img src="src/LazyCat/Assets/AppreciationCode.jpg" width="420" alt="作者赏赞码">
</p>
