# CuttingOptimizer · 型材下料优化

**1.6.6 · Windows x64 · .NET 10 Desktop · WPF**

输入母料定尺、成品长度与数量，比较不同下料方案，导出 Word 下料单。支持同种材料多定尺、0.1 mm 精度、三种锯缝规则和四种界面主题。无需 AutoCAD，生成 Word 文件无需安装 Office。

[下载程序](https://github.com/Aria-Lxc/CuttingOptimizer/releases/download/v1.6.6/CuttingOptimizer-1.6.6-win-x64.zip) · [全部附件与校验值](https://github.com/Aria-Lxc/CuttingOptimizer/releases/tag/v1.6.6) · [操作说明](QUICKSTART.txt) · [业务规则](REQUIREMENTS.md) · [算法与校验](ALGORITHM.md) · [第三方授权](THIRD_PARTY.md)

![示例订单的用料、切法和余料比较](docs/preview.png)

## 首次使用

1. 安装微软官方 [.NET 10 **Desktop Runtime**，Windows x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) 和 [Visual C++ v14 **x64** 运行库](https://aka.ms/vc14/vc_redist.x64.exe)。已有对应环境可跳过。
2. 下载 **CuttingOptimizer-1.6.6-win-x64.zip**，完整解压到独立文件夹，保留 worker 目录。其他 ZIP 用于阅读源码。
3. 双击 **CuttingOptimizer.Desktop.exe**。本版使用独立目录 `%LOCALAPPDATA%\CuttingOptimizer-GitHub` 保存最近五次历史及主题，不会从旧版自动迁移订单，无需卸载旧版。

## 用一组数据检查锯缝设置

母料 6000 mm，成品 1998 mm × 3，锯缝 3 mm。仅件间扣缝时需要 5994 + 6 = 6000 mm，一根刚好。每件扣一次时需要 6003 mm，必须分到两根。

每次计算一种材料。先比较母料总长，再比较根数。在相同条件下可对照「切法最少」和「余料最集中」。请查看各项目标的证明状态。限时或手动停止时，已通过数量与长度校验的方案可能仍未证明最优。实际下料前请复核订单、工艺和首件。

## 开发与验证

在 Windows x64 使用 .NET SDK 10.0.404、PowerShell 7 和 VC++ v14 x64。先解压同版本运行包，取得其中锁定的 PackingSolver。下列命令在源码根目录执行，第一行路径请换成实际位置。

```powershell
$runtime = 'C:\Tools\CuttingOptimizer-1.6.6'
./scripts/Get-Packages.ps1 -RuntimeFolder $runtime
./scripts/Build-Stage0.ps1
./scripts/Test-Public.ps1
```

还原脚本只获取固定的 NuGet 版本并校验摘要。可离线预置 dependencies.sha256 中的文件到 .local 下的对应路径。非默认 SDK 路径用 -Sdk 指定 dotnet.exe。编译脚本创建独立 artifacts 子目录，位置写入 artifacts/current.txt。默认不安装、不创建快捷方式。若要从源码复核第三方组件，请下载[对应源码归档](https://github.com/Aria-Lxc/CuttingOptimizer/releases/download/v1.6.6/CuttingOptimizer-1.6.6-ThirdPartySources.zip) 并参阅 [第三方声明](THIRD_PARTY.md)。

[权利说明](NOTICE.md) · [反馈问题](https://github.com/Aria-Lxc/CuttingOptimizer/issues)。提交反馈时请使用虚构订单并移除真实业务数据。

