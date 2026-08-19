# Copilot Ollama Bridge

一个基于 **.NET 10** 开发的Ollama代理服务程序，将多个 OpenAI Chat Completions 或 Anthropic Messages 兼容上游统一暴露为可用于 Visual Studio Copilot 的 Ollama 兼容服务，。

> 本项目不是 Ollama 本体，也不会在本地运行模型。它负责模型发现、公开名称映射、请求路由和协议转换。

## 最终效果

<p align="center">
  <img src="images/demo.png" alt="Copilot Ollama Bridge 管理界面" width="49%" />
  <img src="images/demo2.png" alt="Copilot Ollama Bridge 使用效果" width="49%" />
</p>

## 快速开始

### 使用发布包

1. 从 GitHub Releases 下载 Windows x64 发布包。
2. 解压到当前用户有写入权限的目录，例如 `D:\Apps\CopilotOllamaBridge\`。
3. 运行 `CopilotOllamaBridge.exe`。
4. 添加供应商并保存模型。
5. 在客户端中使用默认地址 `http://127.0.0.1:11434`。

详细配置步骤见 [使用文档](docs/USER_GUIDE.md)。

### 从源码运行

环境要求：Windows 10 或更高版本、.NET 10 SDK、可访问 NuGet 软件源。

```powershell
git clone <your-repository-url>
cd CopilotOllamaBridgeNet
dotnet restore .\CopilotOllamaBridgeNet.slnx
dotnet run --project .\src\CopilotOllamaBridge\CopilotOllamaBridge.csproj
```

## 配置示例

### OpenAI 兼容供应商

| 配置项         | 示例                            |
| -------------- | ------------------------------- |
| 协议           | `OpenAI Chat Completions API` |
| 基础地址       | `https://api.openai.com/v1`   |
| 公开模型名     | `my-gpt`                      |
| 上游实际模型名 | `gpt-4.1`                     |

程序自动追加 `/chat/completions`。

### Anthropic 兼容供应商

| 配置项         | 示例                             |
| -------------- | -------------------------------- |
| 协议           | `Anthropic Messages API`       |
| 基础地址       | `https://api.anthropic.com/v1` |
| 公开模型名     | `my-claude`                    |
| 上游实际模型名 | `claude-sonnet-4-5`            |

程序自动追加 `/messages`，并使用固定请求头 `anthropic-version: 2023-06-01`。

## 兼容端点

| 方法     | 路径                     | 用途                        |
| -------- | ------------------------ | --------------------------- |
| `GET`  | `/api/version`         | Ollama 版本探测             |
| `GET`  | `/api/tags`            | Ollama 模型列表             |
| `POST` | `/api/show`            | Ollama 模型能力和限制       |
| `GET`  | `/api/ps`              | Ollama 运行模型列表兼容响应 |
| `POST` | `/api/chat`            | Ollama Chat API             |
| `GET`  | `/v1/models`           | OpenAI 模型列表             |
| `GET`  | `/models`              | 模型列表兼容别名            |
| `POST` | `/v1/chat/completions` | OpenAI Chat Completions     |
| `POST` | `/chat/completions`    | Chat Completions 兼容别名   |

公开模型名必须全局唯一。只有供应商和模型都启用时，模型才会被客户端发现。

## 使用说明

1. 在服务中配置上游大模型供应商接口和可使用的模型
2. Visual Studio 2026 更新到最新版本
3. 打开GitHub Copilot对话助手，模型选择下拉框中选择[管理模型]，然后点击[添加模型提供程序]，在[选择可用的供应商]中选择[Ollama]，终结点URL填入本程序代理的地址和端口

## 安全说明

- 建议保持默认监听地址 `127.0.0.1`
- 本地代理没有入站 API Key 或身份验证，不要直接暴露到公网
- API Key 以明文形式保存在 `bridge.db` 中
- 日志可能包含来源 IP、模型名、供应商名、目标域名和异常信息
- 如需跨设备访问，建议使用带鉴权的 HTTPS 反向代理、VPN 或 SSH 隧道

## 许可证

本项目采用 [MIT License](https://opensource.org/license/mit) 开源协议。
