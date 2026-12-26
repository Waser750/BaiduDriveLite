<img src="desktop/ui/logo.png" width="72" alt="百度网盘纯净版图标">

# Baidu Drive Lite · 百度网盘纯净版

Windows 上的轻量网盘客户端，支持文件管理、文件夹上传下载、断点续传、分享转存和深色模式。文件管理与传输使用百度网盘开放平台，**需自行配置 AppKey 和 SecretKey**。独立社区项目，与百度官方无隶属关系。

**[下载 Windows x64 版](https://github.com/Waser750/BaiduDriveLite/releases/latest)** · [配置授权](#首次授权) · [夸克网盘纯净版](https://github.com/Waser750/QuarkDriveLite)

<img src="docs/settings.png" width="532" alt="设置页的网络模式选项，展示当前选项与可用线路。示例数据。">

## 运行环境

- Windows 10 / 11 x64、[.NET 8 桌面运行时 x64](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0) 和 [WebView2 运行时](https://developer.microsoft.com/microsoft-edge/webview2/)。
- 首次授权需要 Chrome，当前版本从 `%ProgramFiles%\Google\Chrome\Application\chrome.exe` 启动。若只在个人用户目录安装了 Chrome，请先确认安装路径。
- 在发布页下载名称含 `win-x64` 的 ZIP，完整解压后启动 `BaiduDriveLite.exe`。请保留同目录的 DLL、配置文件和 runtimes 文件夹。无需安装百度官方桌面客户端。

发布包未签名。可用 PowerShell 的 `Get-FileHash 文件名.zip -Algorithm SHA256` 核对发布页摘要。

## 首次授权

1. 打开[百度网盘开放平台控制台](https://pan.baidu.com/union/console/applist)，按页面要求完成认证，创建「个人使用 → 软件」应用。应用资格及可申请的权限以平台为准。
2. 配置回调地址，逐字复制下面这一行。
   ```text
   http://127.0.0.1:18962/baidu/oauth
   ```
3. 在客户端登录页输入自己的 AppKey 和 SecretKey，点击「在 Chrome 中授权」。只在本机填写密钥，不要粘贴到 Issue、聊天或代码里。
4. 在百度授权页核对账号、域名和应用名称。需要管理根目录及其他目录时选择「全盘授权」。确认后等待客户端显示文件列表。授权期间本机会监听 18962 端口，若端口被占用，请先检查是否已有授权窗口。

## 网盘文件预览

在「我的文件」或搜索结果里点击文件名，或勾选单个文件后点「预览」。用右上角箭头切换当前页的文件，Esc 关闭。需要保存原件时点击「下载」。预览不会新建下载任务，仍会消耗网络流量。

<img src="docs/preview.png" width="820" alt="客户端内的中文 PDF 预览，示例文件。">

| 类型 | 可以查看的内容 |
| --- | --- |
| 图片 | JPEG、PNG、GIF、WebP、AVIF、BMP、ICO、SVG 等，可缩放和旋转。另支持部分 TIFF 首图、TGA、8 位 PSD 合成图。 |
| 音视频 | MP4、WebM、MP3、M4A、WAV、FLAC、OGG 等可拖动进度条。实际播放取决于系统和 WebView2 支持的容器及编码，不进行云端转码。 |
| PDF | 分段读取，支持翻页、页码跳转、缩放和旋转。使用左右方向键翻页。加密 PDF 请下载后打开。 |
| 办公文件 | DOCX、XLSX、PPTX、ODT、ODS、ODP 和部分 DOC、XLS、PPT。提取正文、表格或幻灯片文字，可能省略图片、样式和批注。数值按原始值显示，不计算公式，不运行宏。 |
| 电子书和漫画 | EPUB 按章节阅读，CBZ 按图片翻页。 |
| 文本、代码、字幕 | 支持 UTF-8、GB18030、Big5、UTF-16 等编码。Markdown 提供简易排版，JSON 可格式化，CSV 和 TSV 可切换表格和原文。HTML 和脚本以原文显示。 |
| 压缩包 | ZIP、JAR、APK 等 ZIP 类文件及 TAR、TGZ、RAR 4/5 可查看目录。普通 GZ 仅显示首个成员信息。加密目录、分卷和部分压缩方法不支持。 |
| 字体及其他 | TTF、OTF、WOFF、WOFF2 可输入样张并调节字号。无法识别的二进制文件显示开头的十六进制数据。 |

使用最新版 [WebView2](https://developer.microsoft.com/microsoft-edge/webview2/)。客户端从网盘按需读取原文件，在本机解析，不会把文件提交给第三方预览服务。部分格式需读取整个文件。视频跳转、文档翻页和重试可能重新请求数据。关闭窗口或切换文件后旧预览会失效。

为控制资源用量，文本最多读取前 2 MiB，图片与旧 Office 文件最多 32 MiB，字体最多 16 MiB，PDF 最多 512 MiB。TIFF、TGA、PSD 另限 1200 万像素。现代 Office 和电子书单个解压部件最多 8 MiB。超长表格和大型压缩目录可能只显示一部分。复杂排版、缺少字体或特殊编码可能影响显示，请保留原件。

## 转存与下载

「我的文件」中点「链接转存」，粘贴百度分享链接或带提取码的分享文字。第一次保存时点击「网页登录」，在独立窗口登录同一个账号，点「返回纯净版并刷新」。预览、勾选需要的项目并确认目标目录，可选转存后自动下载。

转存使用百度网页会话，和开放平台授权分开保存。会话过期或出现验证码时需重新验证。遇到结果不明确的提示，请先查看保存目录，避免重复提交。仅使用有权访问和保存的文件。

右上角设置可调整下载目录、并行数、网络模式和主题。默认八路智能选路，实际并行数随文件和服务器响应变化。关闭后可在传输记录里继续未完成的任务。速度取决于线路、账号权益与服务端限制。

## 恢复与卸载

传输记录按账号保存在应用数据目录的 tasks 子目录中。若某条记录无法读取，登录后会提示未载入的数量。程序会保留原记录和下载分片。文件被占用或权限不足时会暂停新增任务，请先关闭应用并备份完整数据目录，检查权限或占用后重启。仍有未载入的记录时，重新添加前请核对本地和云端是否已有同名文件。批量添加失败会尝试撤回本批新任务，已建目录、已完成的云端操作和意外断电不在回滚范围内。

同批下载遇到重名会自动编号。若名称超过 Windows 单个文件名长度限制，会缩短名称以留出编号空间。传输完成后任务记录写入失败时，仍显示已完成和写入警告，请先核对结果，避免重复提交。退出时会重试未保存的状态。若仍提示保存失败，请先备份并检查权限、磁盘余量和文件占用。取消传输会放弃下载分片，记录与分片分布在不同文件中，断电或磁盘故障时不能保证同时更新。

卸载前请核对需要保留的下载和未完成任务。若需清除本地登录信息，先在应用内退出账号，再关闭程序。可移除解压目录和自己创建的快捷方式。另行处理 %LOCALAPPDATA%\BaiduDriveLite 中的凭据、网页登录资料与任务记录，避免误删仍需续传的数据。下载目录中的文件和分片独立保存。删除本地文件不会撤销平台授权。无需卸载共享的 .NET 或 WebView2 运行时。

## 隐私与网络

- 应用密钥、令牌和任务记录使用当前 Windows 用户的 DPAPI 加密。转存网页使用独立的 WebView2 用户资料。不要分享 `%LOCALAPPDATA%\BaiduDriveLite`。退出账号会清除该账号的应用凭据和转存网页登录，任务记录和已下载的分片会保留。
- 智能选路可尝试物理网卡 IPv6、IPv4、系统解析和系统代理。按需通过阿里 DNS 查询下载域名。直连可能绕过系统代理或 TUN，服务端可见出口 IP。代理探测及下载也可能计费。有代理要求时请选择「跟随系统代理」并检查系统规则。外部授权页使用 Chrome 的网络设置。

## 构建与离线测试

安装 .NET 8 SDK、Node.js 22 或更新版本及 PowerShell 7。在仓库根目录运行以下命令。脚本会从 NuGet 下载指定版本的 WebView2 SDK 并核验 SHA-256。

```powershell
./build.ps1 -Publish
./build.ps1 -Test
./build/artifacts/bin/Checks/release/Checks.exe
node tests/share_mock.js
```

输出目录为 `BaiduDriveLite-0.2.1`。离线测试使用模拟服务和本地生成的样本，无需输入网盘凭据。

## 许可

应用按 [AGPL-3.0-only](LICENSE) 发布。文件管理和传输界面改编自 [Quark Drive Lite](https://github.com/xiaodianshiuwu/quark-drive-lite)。本修改版增加百度开放平台授权、独立转存登录、百度传输和选路实现。参见[版权及改动说明](desktop/NOTICE.txt)和 [WebView2 许可与声明](licenses)。

预览使用 [Mozilla PDF.js 6.5.438](https://www.npmjs.com/package/pdfjs-dist/v/6.5.438)（Apache-2.0）。本地 UI 目录的 pdf.js 和 pdf.worker.js 来自该发行包的 build/*.min.mjs，pdfmaps.js 将 cmaps 和 standard_fonts 中的二进制资源按文件名封装为 Base64。相关授权见 [PDF.js](licenses/PDFjs-LICENSE.txt)、[Adobe CMaps](licenses/Adobe-CMaps-LICENSE.txt)、[Foxit](licenses/Foxit-LICENSE.txt) 和 [Liberation](licenses/Liberation-LICENSE.txt)。
