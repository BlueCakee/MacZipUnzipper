# MacZip 解压工具 (MacZipUnzipper)

一个专为 Windows 设计的轻量级、零依赖、单文件（~22 KB）图形界面解压工具，专门解决 **macOS 打包的 ZIP 文件在 Windows 下解压乱码或无法解压** 的问题。

## 为什么需要这个工具？

macOS 归档实用工具打包 ZIP 时，文件名通常使用 UTF-8 字节但**不设置 ZIP 的 UTF-8 标志位（`0x800`）**，且会混入 `__MACOSX/`、`._*`、`.DS_Store` 等元数据文件，文件名还可能使用 Unicode NFD 拆分编码或包含 Windows 非法字符（如 `:`、`?`）。Windows 自带解压工具按 GBK 解码时就会出现乱码或直接报错无法解压。

## 核心特性

- **纯原生单文件 `.exe`**：基于 Windows 10/11 内置的 `.NET Framework 4.x` 编译，体积仅约 22 KB，无需安装 Python 或任何运行库，发给同事直接双击即可运行。
- **多种触发方式**：
  - 双击打开窗口，拖入单个或多个 `.zip` 文件，或点击按钮选择；
  - 支持直接拖入整个文件夹，自动递归扫描其中的所有 `.zip` 批量解压；
  - 支持直接将 `.zip` 文件拖到 `.exe` 图标上启动并自动解压。
- **智能编码识别**：优先严格按 `UTF-8` 解码，非 UTF-8 自动回退 `GBK`（兼容 Windows 老压缩包），并自动将 macOS NFD 文件名规范化为 NFC。
- **自动清理与安全防护**：自动跳过 `__MACOSX/`、`._*`、`.DS_Store`；自动替换 Windows 非法文件名字符（`< > : " | ? *` 等）；内置 Zip Slip 路径穿越防护。
- **智能目录与不覆盖**：解压到原 zip 同级目录，智能避免套娃目录；目标目录已存在时自动重命名为 `名称 (1)`、`名称 (2)`，始终保留原 zip 文件。
- **结果快捷跳转**：窗口列表展示每个包的状态、文件数、识别编码和输出目录，双击条目或点击「打开选中目录」直接打开资源管理器；单包解压支持勾选自动打开目录。

## 从源码编译

无需安装 Visual Studio，Windows 10/11 自带 `.NET Framework 4.x` 编译器（`csc.exe`），直接在 PowerShell 中运行：

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

编译完成后会在 `dist\MacZip解压工具.exe` 生成独立可执行文件。也可以指定自定义输出路径：

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -OutExe "D:\MacZip解压工具.exe"
```

## License

[MIT](LICENSE)
