# VmScribe

Windows 离线听写工具，按 VMware 实例捕获播放的语音，实时识别普通话和英语。

Offline Chinese and English transcription for one VMware instance on Windows. Select the VM, start transcription and save timestamped text without recording the host microphone.

## 从源码运行

使用 Windows 11 x64、.NET 10 SDK、MinGW-w64 UCRT x64。确保 PowerShell 能找到 g++ 和 dotnet。

```powershell
.\fetch-runtime.ps1
.\build.ps1
.\bin\VmScribe.exe
```

首次准备依赖需要联网。脚本下载指定版本的 sherpa-onnx、ONNX Runtime 和双语 Zipformer 模型，并按 runtime-sha256.json 校验文件。已有兼容运行目录时可直接传给 build.ps1 的 -AppDir 参数。

启动 VMware Workstation，刷新列表，选中对应进程后开始转写。确认后的文本写入程序旁的“转写记录”文件夹。停止时会处理尾音。时间代表主机识别时间。请仅转写有权处理的音频。

[操作说明](使用说明.txt) · [模型来源和许可](licenses/NOTICE.txt)
