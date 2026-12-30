# MK724

Windows 进程限制器：为指定进程设置优先级和可用 CPU 核心，并在运行期间持续自动校正。

> 运行说明：此程序目前只在 Windows 11 25H2 上实际运行过，其他 Windows 版本尚未测试。

## 功能

- 按进程名添加规则，分别设置优先级和 CPU 核心，不内置任何特定软件的规则。
- 优先级可选：低、低于正常、正常、高于正常、高。
- CPU 核心支持单个核心、多个核心和范围，例如 `23`、`0-1`、`0-3,5`；留空或填“全部”表示不限制核心。
- 进程名可带 `.exe` 后缀；多个进程名用空格或逗号分隔，可一次添加相同的优先级和 CPU 设置。
- 每 0.75 秒检查一次，设置被改回时会自动重新应用。
- 规则保存到 `%LOCALAPPDATA%\ProcessLimiter\custom-processes.txt`，下次启动自动载入。
- 关闭窗口会最小化到托盘，后台继续运行。

## 系统要求

- Windows 10 / 11
- 管理员权限（程序清单要求提升；否则可能无法修改受保护进程）
- .NET Framework 4.x 运行时（Windows 10/11 自带）

## 使用

1. 打开程序，在“进程名”输入框填写要限制的进程名，可带 `.exe` 后缀。
2. 选择优先级，填写允许使用的 CPU 核心（留空表示全部核心）。
3. 点击“添加规则”，规则立即生效并持续校正。
4. 在规则列表中选中一条，点击“移除选中”（或按 Delete）即可删除；移除只会停止继续限制，不会还原该进程已生效的设置。

程序不会自动创建任何规则，所有限制都来自你手动添加的规则。请只对你有权限调整的进程使用。

## 构建

不依赖 Visual Studio 或 .NET SDK，直接使用 .NET Framework 自带的 `csc.exe`：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

生成 `build\ProcessLimiter.exe`。

运行自测：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\test.ps1
```

自测需要能够修改测试进程的优先级和 CPU 相关性；权限不足时可能失败。

## 目录

- `src/` 程序源码（C# WinForms）
- `tests/` 自测与测试用进程
- `assets/` 程序图标
- `build.ps1` / `test.ps1` 构建与自测脚本

## 说明

- 程序不随系统启动，也不安装服务；只有打开时才会运行。
- 优先级和 CPU 相关性需要通过 Windows 进程 API 修改，目标进程受保护或权限不足时会显示失败原因。

## 许可证

本项目采用 [MIT + NO CLAUDE License (MITNC-1.0)](LICENSE)。该许可证基于 MIT，并排除了 Anthropic 及其关联方；完整条款见 [LICENSE](LICENSE)。
