# OR-Tools 与 Protobuf 第三方声明

本说明适用于随 Windows x64 版程序分发的 Google.OrTools 9.15.6755、Google.OrTools.runtime.win-x64 9.15.6755 及 Google.Protobuf 3.33.1。保留各权利人的原始版权、授权、免责声明和责任限制。各部分适用其各自的许可证。程序其余部分的使用约定不改变第三方许可授予的权利。

## COIN-OR 与 Eigen 源码获取

随本程序提供的 COIN-OR 受许可覆盖部分的源代码按相应的 Eclipse Public License 提供。Eigen 中受 Mozilla Public License 2.0 覆盖的部分以 MPL 2.0 提供。可从 [CuttingOptimizer 的 GitHub Releases](https://github.com/Aria-Lxc/CuttingOptimizer/releases) 选择 1.6.6，免费下载与运行包同次发布的 `CuttingOptimizer-1.6.6-ThirdPartySources.zip`。解压后进入 `OR-Sources/`，`original/` 中为各组件源文件归档，`patches/` 中为 Google 的配套补丁。请保留源码附带的原始许可证、修改记录和归属信息。也可直接从下列上游取得源码和[对应补丁](https://github.com/google/or-tools/tree/551ad10d94835c99e5e1e684500d3db398c0e345/patches)。

| 组件 | 对应分支或版本与公开源码 | 构建补丁 |
| --- | --- | --- |
| CoinUtils | [cmake/2.11.12](https://github.com/Mizux/CoinUtils/tree/6fc9606ffd6b2120ba211bfec6fe99ab3db5dfd6) | coinutils-2.11.patch |
| Osi | [cmake/0.108.11](https://github.com/Mizux/Osi/tree/ab3d7568384854c7c2bcd53f608c7b4b31a3f033) | osi-0.108.patch |
| Clp | [cmake/1.17.10](https://github.com/Mizux/Clp/tree/14ab15c7dfc59b6bdb5455d42a2d5e9e1ec28a75) | clp-1.17.patch |
| Cgl | [cmake/0.60.9](https://github.com/Mizux/Cgl/tree/75d3994612b992a48574d297479d8aede41611a2) | cgl-0.60.patch |
| Cbc | [cmake/2.10.12](https://github.com/Mizux/Cbc/tree/61358ddd277362186547caff464f2266c26ced10) | cbc-2.10.patch |
| Eigen | [3.4.0](https://gitlab.com/libeigen/eigen/-/tree/3.4.0) | eigen3-3.4.0.patch |

五个 COIN-OR 归档根目录的许可为 [EPL 2.0](EPL-2.0.txt)，同名源码子目录另有 [EPL 1.0](EPL-1.0.txt)。两套文本均随附，具体范围依各文件自身声明。对于 EPL 覆盖的程序，在适用法律允许的范围内，各贡献者不作包括所有权、不侵权、适销性和特定用途适用性在内的明示或暗示保证，亦不承担包括直接、间接、特殊、附带及后果性损失和利润损失在内的赔偿责任。完整条款请参阅许可证原文。

Eigen 的[许可说明](Eigen-README.txt)、[MPL 2.0](Eigen-MPL-2.0.txt) 和 [BSD](Eigen-BSD.txt) 文本随附。Google 的构建定义设置 EIGEN_MPL2_ONLY。下载的完整上游源码归档中也有未编入 DLL 的文件，使用或再分发这些文件应核对各自声明。

## 归属与许可

程序保留以下上游发行的 DLL。[文件表](nuget-files.csv)提供 12 个文件的 NuGet 包名、包内路径、程序相对路径和 SHA-256。包来自 [Google.OrTools](https://www.nuget.org/packages/Google.OrTools/9.15.6755)、[Windows 原生包](https://www.nuget.org/packages/Google.OrTools.runtime.win-x64/9.15.6755) 和 [Google.Protobuf](https://www.nuget.org/packages/Google.Protobuf/3.33.1)。第三方源码版本依 [Google 的构建定义](https://github.com/google/or-tools/blob/551ad10d94835c99e5e1e684500d3db398c0e345/cmake/dependencies/CMakeLists.txt)选取。表中 COIN-OR 提交对应取得源码时解析的分支，NuGet 中没有逐项列明这些历史构建提交。上游分支可能移动。

- **OR-Tools**　Copyright 2010–2025 Google LLC。Apache License 2.0，见随包许可证目录的 or-tools.txt。原版依赖修改记录见 [Google 补丁集](https://github.com/google/or-tools/tree/551ad10d94835c99e5e1e684500d3db398c0e345/patches)。
- **Protocol Buffers、RE2、Abseil、utf8_range、Boost 和 zlib**　随包包含 protobuf.txt、re2.txt、abseil.txt、utf8-validity.txt、boost.txt 和 zlib.txt。原生 Protobuf v33.1 与托管包使用同一 BSD 文本。Boost 的 1.87.0 许可与随包 Boost Software License 1.0 原文相同。
- **bzip2**　Copyright (C) 1996–2010 Julian R Seward。bz2.dll 的文件版本为 1.0.6，内部另有 1.1.0 字符串。构建引用 master。随包同时保留 bzip2.txt 和 [上游 COPYING 快照](BZip2-snapshot-COPYING.txt)，不依赖单一的文件版本号判断来源。
- **HiGHS**　随包 highs.txt 保留 v1.12.0 上游 MIT 许可，DLL 内声明为 “Copyright (c) 2025 HiGHS under MIT licence terms”。另有 [filereaderlp，Michael Feldmeier](HiGHS-filereaderlp-MIT.txt)、[pdqsort，Orson Peters](HiGHS-pdqsort.txt)、[zstr 来源](HiGHS-zstr-README.txt)及 [Boost Software License](HiGHS-Boost.txt)。
- **SCIP 与 SoPlex**　主许可见 scip.txt、soplex.txt，均为 Apache 2.0。另附 [TCLIQUE](SCIP-tclique.txt)、[TinyCThread](SCIP-TinyCThread.txt)、[fmt](SoPlex-fmt.txt) 以及 [zstr](zstr-MIT.txt)。HiGHS 与 SoPlex 均包含来自 Matei David、Ontario Institute for Cancer Research 的 zstr。

[附加许可原文清单](notice-sources.sha256.txt)按 SHA-256、文件名、上游地址列出。部分文本因多个组件共用只附一份。原文中若引用相对路径，应从相应上游源码目录解读。
