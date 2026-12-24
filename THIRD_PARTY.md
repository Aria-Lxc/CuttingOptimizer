# 第三方软件与源代码获取说明 · 1.6.6

本版保留了上游求解器二进制，未自行修改这些文件。第三方组件按各自条款提供。每个组件的版权、署名、许可与免责声明请查阅随附的原文。第三方贡献者不代表本项目提供担保或承担额外责任，在适用法律允许的范围内以相应许可证的免责声明和责任限制为准。

## 受 EPL 和 MPL 覆盖的源码

**本发行版中受 Eclipse Public License 约束的 COIN-OR 代码以适用的 EPL 提供源码；受 Mozilla Public License 2.0 约束的 Eigen 代码以 MPL 2.0 提供源码。** 可从 [GitHub Release v1.6.6](https://github.com/Aria-Lxc/CuttingOptimizer/releases/tag/v1.6.6) 免费下载 [CuttingOptimizer-1.6.6-ThirdPartySources.zip](https://github.com/Aria-Lxc/CuttingOptimizer/releases/download/v1.6.6/CuttingOptimizer-1.6.6-ThirdPartySources.zip)。解压后按以下路径取得上游文件和适用的修改。

| 所在目录 | 内容及来源 |
|---|---|
| OR-Sources | OR-Tools 依赖的 CoinUtils、Osi、Clp、Cgl、Cbc 和 Eigen 原始源码归档，Google 构建补丁、来源与复原方法。详见 [OR-Tools 随包声明](licenses/OR-Tools/README.zh-CN.md)。 |
| Packing-Sources | PackingSolver 所用 Windows COIN-OR 构建输入对应的 Clp、CoinUtils、Osi 源码及核对记录。详见 [PackingSolver 随包声明](licenses/PackingSolver/README.md)。 |

两组 COIN-OR 的版本不同，请保留各自的归档与文件级声明。[EPL 1.0](licenses/OR-Tools/EPL-1.0.txt)、[EPL 2.0](licenses/OR-Tools/EPL-2.0.txt) 及 [MPL 2.0](licenses/OR-Tools/Eigen-MPL-2.0.txt) 原文均已随附。应用的权利说明不改变这些许可证赋予的权利。上游已作的修改按原项目记录和补丁提供，构建方式参见对应目录。若链接失效，可使用两个随包声明列出的上游来源或通过[项目问题页](https://github.com/Aria-Lxc/CuttingOptimizer/issues)反馈。

## 运行包组件

| 组件 | 随附材料 |
|---|---|
| [Google OR-Tools 9.15.6755](https://www.nuget.org/packages/Google.OrTools/9.15.6755) 及 [Windows x64 原生库](https://www.nuget.org/packages/Google.OrTools.runtime.win-x64/9.15.6755) | [Apache-2.0](licenses/or-tools.txt)。[原生组件明细](licenses/OR-Tools/README.zh-CN.md)及 [DLL 校验表](licenses/OR-Tools/nuget-files.csv)。 |
| [Google.Protobuf 3.33.1](https://www.nuget.org/packages/Google.Protobuf/3.33.1) | [BSD-3-Clause](licenses/protobuf.txt)。还保留原生 Protobuf、utf8_range、Abseil、RE2 相关许可。 |
| [PackingSolver 一维 CLI](https://github.com/fontanf/packingsolver/tree/3c242455cccd26b905907044b460d2304ca80718) | [MIT](licenses/packingsolver.txt)。[历史构建溯源](licenses/PackingSolver/Provenance.json)与 JSON、HiGHS 等附加声明随包提供。 |
| 其他原生依赖 | [许可来源索引](licenses/sources.txt)含 Fontan 系列、Boost、两版 HiGHS、SCIP、SoPlex、zlib 等。额外附带的许可文本供查阅，不表示所有上游可选组件都已启用。 |

## 运行环境和核验边界

- 采用依赖框架部署，Windows x64 上需另行安装 [Microsoft .NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) 和 [Microsoft Visual C++ v14 x64](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist)。不附带微软运行时安装器或自包含共享框架。应用启动器由 .NET SDK 构建，[MIT 文本](licenses/netcore.txt)和[相关通知](licenses/netcore-notices.txt)保留供查阅。
- 运行包根目录 files.sha256 用于检验随包文件。dependencies.sha256 固定七份 NuGet 包及 PackingSolver。部分非 Windows 的传递依赖仅在还原时使用。
- 第三方材料根据锁定的二进制、上游源码及构建记录整理。部分上游构建引用分支，例如 bzip2。没有上游所有静态链接项的完整构建证明，不能据此保证工具链能逐字节复现第三方二进制。
