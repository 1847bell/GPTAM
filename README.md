# GPTAM · 本地 GPT 账号管理器

GPTAM 是用 C#、.NET 10、Avalonia 和 TKCode.Arc 构建的 Windows 桌面应用。它用 SQLite 保存账号、密码、2FA 密钥和反代提取信息。

## 安装与运行

Windows x64 发布包需要本机安装 [.NET 10 Runtime（Windows x64）](https://dotnet.microsoft.com/download/dotnet/10.0#runtime-10.0)。安装后解压发布包，双击 `GPTAccountManager.exe`。

从源码运行需要 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。

```powershell
dotnet run --project GPTAccountManager.csproj
```

生成依赖本机 .NET 10 Runtime 的 Windows x64 单文件程序。

```powershell
dotnet clean GPTAccountManager.csproj -c Release -r win-x64
dotnet publish GPTAccountManager.csproj -c Release -r win-x64 --no-self-contained -p:PublishSelfContained=false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=embedded -o bin/publish/win-x64
```

## 使用说明

1. 点击「新增账号」，选择「账号密码」或「反代」。
2. 「账号密码」填写账号、密码和 Base32 格式的 2FA 密钥。程序在本地每 30 秒生成新的 6 位验证码。详情中可分别复制账号、密码和当前验证码。
3. 「反代」填写提取码和完整的 HTTP 或 HTTPS 网址。详情中可复制提取码和网址，也可用默认浏览器打开网址。
4. 在主列表双击账号查看或修改详情。选中条目并点击「归档」后，可在「已归档」中查看。
5. 程序按本地日期在当天首次启动时删除归档超过 15 天的记录。

## 软件截图

截图使用演示数据。

### 账号列表

![GPTAM 主界面](docs/screenshots/accounts.png)

### 账号密码与 2FA

![账号密码详情和实时 2FA 验证码](docs/screenshots/credentials.png)

### 反代详情

![反代提取码与网址](docs/screenshots/extraction.png)

### 已归档

![已归档账号列表](docs/screenshots/archive.png)

## 本地数据

数据库保存在 `%LOCALAPPDATA%\GPTAccountManager\accounts.db`。密码、2FA 密钥、提取码和完整提取网址使用当前 Windows 用户的 DPAPI 加密。账号名和反代站点的主机名用于列表展示。备份可以在同一 Windows 用户环境下使用。

项目按 [GPL-3.0](LICENSE) 发布。第三方图标声明见 [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)。
