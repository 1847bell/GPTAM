# GPTAM · 本地 GPT 账号管理器

GPTAM 是用 C#、.NET 10 和原生 Windows Forms 构建的 Windows 桌面应用。它用 SQLite 保存账号、密码、2FA 密钥和反代提取信息。

## 安装与运行

Windows x64 发布包 `GPTAM-win-x64.zip` 需要本机安装 [.NET 10 Desktop Runtime（Windows x64）](https://dotnet.microsoft.com/download/dotnet/10.0#desktop-10.0)。安装后解压，双击 `GPTAM.exe`。

从源码运行需要 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。

```powershell
dotnet run --project GPTAM.csproj
```

生成依赖本机 .NET 10 Desktop Runtime 的 Windows x64 单文件程序。

```powershell
dotnet publish GPTAM.csproj -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=embedded -o bin/publish/WinForms/GPTAM
Compress-Archive -Path bin/publish/WinForms/GPTAM/GPTAM.exe, bin/publish/WinForms/GPTAM/THIRD-PARTY-NOTICES.txt, LICENSE -DestinationPath bin/publish/WinForms/GPTAM-win-x64.zip -Force
```

## 使用说明

1. 点击「新增账号」，选择「账号密码」或「反代」。新增和编辑时都必须填写备注。
2. 「账号密码」填写账号、密码和 Base32 格式的 2FA 密钥。程序在本地每 30 秒生成新的 6 位验证码。详情中可分别复制账号、密码和当前验证码。
3. 「反代」填写提取码和完整的 HTTP 或 HTTPS 网址。新增时，备注会自动填入网址的主机名，手动修改备注后即停止自动填入。详情中可复制提取码和网址，也可用默认浏览器打开网址。
4. 新增账号时可用日历选择购买日期，默认是本地当天，显示格式为 `yyyy-MM-dd`。购买日期和金额都可留空，也可在详情中修改。
5. 在主列表选中账号，点击「归档」，选择归档原因「到期」（默认）、「封禁」、「401」或「其他」后确认。可在「已归档」中查看原因、移出归档或永久删除账号。移出归档时清除原因。
6. 在「设置」调整归档保留天数，默认 15 天。程序每天首次启动时比较本地日期，删除归档日期距当天超过该天数的账号。设为 0 时关闭自动删除。
7. 在「财务统计」用日历选择购买日期，默认范围为本月 1 日至今天，包含起止两天。可查看普通和已归档账号的金额合计，并导出当前结果为 Excel。清除两端日期后，也会显示仅填写金额的记录。
8. 如需初始化数据库，可在「设置」选择「删除数据库文件」。确认后删除本地数据库并退出程序，操作不可回退。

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

### 设置

![归档保留天数和数据库设置](docs/screenshots/settings.png)

### 财务统计

![按购买日期筛选记录并导出 Excel](docs/screenshots/finance.png)

## 本地数据

数据库保存在 `%LOCALAPPDATA%\GPTAccountManager\accounts.db`。密码、2FA 密钥、提取码和完整提取网址使用当前 Windows 用户的 DPAPI 加密。「账号」「已归档」「财务统计」及 Excel 导出的「账号/备注」列显示账号密码记录的账号名，或反代记录的备注。备份可以在同一 Windows 用户环境下使用。

项目按 [GPL-3.0](LICENSE) 发布。第三方图标声明见 [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)。
