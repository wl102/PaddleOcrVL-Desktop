# PaddleOcrVL-Desktop

[![License](https://img.shields.io/badge/License-Apache%202.0-blue.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D6.svg)](#)
[![Framework](https://img.shields.io/badge/.NET%20MAUI-9.0-512BD4.svg)](#)
[![Model](https://img.shields.io/badge/Model-PaddleOCR--VL--1.8--GGUF-10B981.svg)](https://huggingface.co/PaddlePaddle/PaddleOCR-VL-1.8-GGUF)

一个极简、高权限、完全本地推理的 Windows 桌面 OCR 客户端，基于 **.NET MAUI** 与百度最新开源的 **[PaddleOCR-VL-1.8](https://huggingface.co/PaddlePaddle/PaddleOCR-VL-1.8)**（0.9B 视觉语言模型）构建。

安装包**不内置任何模型文件**，软件体积极轻；首次打开后支持一键在线下载（内置 ModelScope 魔搭国内高速源、HF-Mirror 与 HuggingFace 官方源，支持断点续传）。

---

## 核心特性

- **极简交互，两种快捷捕获方式**
  - **区域截图 (`Alt+A`)**：全屏冻结、多屏 DPI 自适应框选，松开即识别。
  - **指选窗口 (`Alt+W`)**：鼠标悬停桌面任意窗口高亮轮廓，单击左键直接捕获并识别（优先使用 `PrintWindow` 无遮挡捕获，自动回退屏幕裁剪）；同时提供「窗口列表」直接点选被遮挡窗口。
  - 同时支持剪贴板粘贴图片与本地图片文件导入。
- **高权限支持（UAC 管理员提权）**
  - 清单内置 `requireAdministrator` 提权配置，避免 Windows UIPI 拦截，可直接捕获管理员权限窗口（如任务管理器、管理员终端、高权限 IDE 等），并在高权限窗口聚焦时保持全局快捷键有效。
- **全能文档识别模式（PaddleOCR-VL-1.8 0.9B）**
  - **文字 OCR**（支持生僻汉字、多语言与少数民族文字）
  - **表格识别**（内置 OTSL → Markdown 表格自动转换）
  - **数学公式**（直接输出 LaTeX 代码）
  - **图表识别** & **印章识别**
- **瘦身安装包 + 在线按需下载**
  - 无需安装 Python、PaddlePaddle 或 PyTorch，通过轻量级 `llama.cpp` (`llama-server`) 在本地运行 GGUF 模型。
  - 默认支持 **Vulkan GPU 加速**（仅 39MB，兼容 NVIDIA / AMD / Intel 显卡），无独显设备可一键切换至 **CPU 模式**（26MB）。
  - 所有模型与引擎均在启动软件后在线下载至 `%LOCALAPPDATA%\PaddleOcrVL-Desktop\`，支持断点续传与镜像自动回退。
  - 使用 Windows Job Object 托管子进程，关闭软件时自动清理后台推理进程，杜绝残留。

---

## 快速开始

### 1. 环境要求

- Windows 10 (1809+) 或 Windows 11 x64
- [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) + `maui-windows` 工作负载

### 2. 本地编译与运行

```powershell
# 安装 MAUI Windows 工作负载（首次）
dotnet workload install maui-windows

# 克隆仓库
git clone https://github.com/wl102/PaddleOcrVL-Desktop.git
cd PaddleOcrVL-Desktop

# 编译并运行
dotnet build src/PaddleOcrVL.Desktop/PaddleOcrVL.Desktop.csproj -c Release
```

运行生成的 `src/PaddleOcrVL.Desktop/bin/Release/net9.0-windows10.0.19041.0/win-x64/PaddleOcrVL.Desktop.exe`（会弹出 UAC 提权确认框）。

### 3. 首次使用

1. 打开软件后，界面顶部会自动展示「模型与下载」面板。
2. 选择下载源（国内推荐 **ModelScope 魔搭**）与计算后端（推荐 **Vulkan GPU**）。
3. 点击 **「一键下载全部」**，自动下载：
   - `llama.cpp` Windows 推理引擎（~39MB）
   - `PaddleOCR-VL-1.8-GGUF.gguf`（~892MB）
   - `PaddleOCR-VL-1.8-GGUF-mmproj.gguf`（~841MB）
4. 下载完成后本地引擎自动启动，按 `Alt+A` 框选截图或 `Alt+W` 点击窗口即可识别。

---

## 项目结构

```text
PaddleOcrVL-Desktop/
├── src/PaddleOcrVL.Desktop/
│   ├── Models/                  # 配置、任务模式、下载进度与捕获模型
│   ├── Services/
│   │   ├── ModelDownloadService.cs   # 多镜像源 + 断点续传在线下载器
│   │   ├── LlamaServerService.cs     # 本地 llama-server 生命周期与健康检查
│   │   ├── PaddleOcrClient.cs        # OpenAI 兼容多模态推理客户端
│   │   └── OtslTableConverter.cs     # OTSL 表格标签转 Markdown 解析器
│   ├── Platforms/Windows/
│   │   ├── app.manifest              # UAC requireAdministrator + PerMonitorV2 DPI
│   │   ├── Win32CaptureOverlay.cs    # 原生双缓冲全屏截图与窗口高亮覆盖层
│   │   ├── WindowsCaptureService.cs  # PrintWindow / BitBlt 捕获与剪贴板支持
│   │   ├── GlobalHotkeyManager.cs    # Alt+A / Alt+W 全局快捷键
│   │   └── ProcessJobTracker.cs      # Windows Job Object 子进程自动回收
│   ├── ViewModels/MainViewModel.cs
│   └── MainPage.xaml                 # .NET MAUI 极简桌面界面
└── .github/workflows/build.yml       # Windows 自动构建 CI（不含模型）
```

---

## 开源致谢

- [PaddlePaddle/PaddleOCR-VL-1.8](https://huggingface.co/PaddlePaddle/PaddleOCR-VL-1.8) & [PaddleOCR-VL-1.8-GGUF](https://huggingface.co/PaddlePaddle/PaddleOCR-VL-1.8-GGUF)（Apache 2.0）
- [ggml-org/llama.cpp](https://github.com/ggml-org/llama.cpp)（MIT）

## 开源协议

本项目基于 [Apache License 2.0](LICENSE) 开源。
