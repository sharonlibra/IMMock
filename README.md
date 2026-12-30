# IMMock

钉钉、飞书、企业微信**消息发送接口**的 Mock 服务，用于 AskForm 等业务系统的测试环境。

- 覆盖 AskForm 实际调用的出站接口：取 token、发消息、发送结果、用户查询、飞书任务、钉钉待办、图片上传等
- Web 管理界面（类似 smtp4dev）：按平台查看收到的消息，并按真实客户端样式还原消息卡片
- 支持修改 Token 有效期，默认 **7200 秒**（与三家官方一致），可以一键让全部 Token 立即过期
- Windows / Linux 通用，支持 IIS 与 Docker 部署
- 零外部 NuGet 依赖，单项目、静态前端，构建和部署都很轻

![界面预览](docs/ui-overview.png)

## 快速开始

```bash
# 需要 .NET 8 SDK
dotnet run --project src/IMMock/IMMock.csproj --urls http://0.0.0.0:5080
```

打开 <http://localhost:5080>。默认端口 5080。

Docker：

```bash
docker compose up -d --build
# 访问 http://localhost:5080
```

## 接入 AskForm

在 AskForm 的 `Web.config` / `app.config` 的 `appSettings` 中，把三家平台的地址指向本服务。

推荐用平台路径前缀区分（Mock 同时兼容不带前缀的官方路径）：

```xml
<appSettings>
  <add key="FeiShuBaseUrl"       value="http://192.168.1.10:5080/feishu" />
  <add key="DingDingOapiBaseUrl" value="http://192.168.1.10:5080/dingtalk" />
  <add key="DingDingApiBaseUrl"  value="http://192.168.1.10:5080" />
  <add key="WeComBaseUrl"        value="http://192.168.1.10:5080/wecom" />
</appSettings>
```

也可以全部只写 origin，由平台原始路径区分（`/open-apis`、`/topapi`、`/v1.0`、`/cgi-bin` 本身不冲突）：

```xml
<add key="FeiShuBaseUrl"       value="http://192.168.1.10:5080" />
<add key="DingDingOapiBaseUrl" value="http://192.168.1.10:5080" />
<add key="DingDingApiBaseUrl"  value="http://192.168.1.10:5080" />
<add key="WeComBaseUrl"        value="http://192.168.1.10:5080" />
```

路径前缀对应关系：

| 平台 | 带前缀路径示例 | 不带前缀（兼容） |
|---|---|---|
| 飞书 | `/feishu/open-apis/im/v1/messages` | `/open-apis/im/v1/messages` |
| 钉钉 | `/dingtalk/topapi/...`、`/dingtalk/v1.0/...` | `/topapi/...`、`/v1.0/...` |
| 企业微信 | `/wecom/cgi-bin/message/send` | `/cgi-bin/message/send` |

说明：

- 前缀只影响 Mock 的路由，不影响返回给 AskForm 的数据格式。
- 已验证 `AlibabaCloud.SDK.Dingtalk 2.2.27` 会保留 `Config.Endpoint` 中的路径：`Endpoint=host:5080/dingtalk` 时，OAuth2 与 Todo 请求分别发到 `/dingtalk/v1.0/oauth2/accessToken`、`/dingtalk/v1.0/todo/users/...`。
- 但 AskForm 当前的 `IntegrationEndpoint.DingDingApiEndpoint` 只取 `Uri.Authority`，会在传给 SDK 前丢掉路径。因此上面的配置里 `DingDingApiBaseUrl` 仍然写成 `http://host:5080`，新版钉钉 API 实际请求 `/v1.0/...`；Mock 保留了这个不带前缀的路由，功能正常。
- 如果希望新版钉钉 API 也严格走 `/dingtalk/v1.0`，把 `AskForm.Core/IntegrationEndpoint.cs` 中的这一行改成保留路径，然后把 `DingDingApiBaseUrl` 配成 `http://host:5080/dingtalk`：

  ```csharp
  public static string DingDingApiEndpoint => GetPart(DingDingApiBaseUrl, "api.dingtalk.com",
      u => u.Authority + u.AbsolutePath.TrimEnd('/'));
  ```

  不要配尾斜杠，SDK 会拼出 `/dingtalk//v1.0/...`；AskForm 现有的 `Get()` 会先 `TrimEnd('/')`，正常配置不会有问题。
- 不配置这些 key 时仍然使用官方地址，线上行为不受影响。
- 切换地址后必须清理 AskForm 的 Token 缓存或重启进程，否则会继续使用真实平台签发的 Token。
- 想快速验证 Token 过期逻辑，请把 AskForm 第三方集成配置里的 **Token 刷新间隔**（`TokenRefreshIntervalSeconds`）调小（例如 30 秒），否则 AskForm 自身会缓存 Token 约 7000 秒，Mock 侧的过期不会立即被感知。

## 已 Mock 的接口

### 飞书（`FeiShuBaseUrl`）

| 方法 | 路径 | 用途 |
|---|---|---|
| POST | `/open-apis/auth/v3/tenant_access_token/internal` | 获取 tenant_access_token |
| POST | `/open-apis/auth/v3/app_access_token/internal` | 获取 app_access_token |
| POST | `/open-apis/im/v1/messages` | 发送 text / post / interactive 消息 |
| DELETE | `/open-apis/im/v1/messages/{message_id}` | 撤回消息 |
| POST | `/open-apis/task/v1/tasks` | 创建任务 |
| PATCH | `/open-apis/task/v1/tasks/{task_id}` | 更新任务 |
| POST | `/open-apis/task/v1/tasks/{task_id}/complete` | 完成任务 |
| POST | `/open-apis/task/v1/tasks/{task_id}/uncomplete` | 取消完成 |
| DELETE | `/open-apis/task/v1/tasks/{task_id}` | 删除任务 |

### 钉钉（`DingDingOapiBaseUrl` / `DingDingApiBaseUrl`）

| 方法 | 路径 | 用途 |
|---|---|---|
| POST | `/v1.0/oauth2/accessToken` | 新版应用 accessToken |
| POST | `/v1.0/oauth2/corpAccessToken` | 第三方企业 corpAccessToken |
| POST | `/v1.0/oauth2/suiteAccessToken` | 第三方 suiteAccessToken |
| POST | `/gettoken` | 旧版 gettoken |
| POST | `/topapi/message/corpconversation/asyncsend_v2` | 工作通知 |
| POST | `/topapi/message/corpconversation/getsendresult` | 工作通知发送结果 |
| POST | `/topapi/v2/user/getuserinfo` | 免登码 code 换 userid（扫码作答/免登，见下） |
| POST | `/topapi/v2/user/getbymobile` | 手机号查 userid |
| POST | `/topapi/v2/user/get` | 用户详情（含 unionid） |
| POST | `/media/upload` | 上传图片，返回 media_id |
| POST | `/v1.0/todo/users/{unionId}/tasks` | 创建待办 |
| PUT | `/v1.0/todo/users/{unionId}/tasks/{taskId}` | 更新待办 |
| DELETE | `/v1.0/todo/users/{unionId}/tasks/{taskId}` | 删除待办 |
| POST | `/v1.0/oauth2/jsapiTickets` | JSAPI ticket |

### 企业微信（`WeComBaseUrl`）

| 方法 | 路径 | 用途 |
|---|---|---|
| GET / POST | `/cgi-bin/gettoken` | 获取 access_token |
| POST | `/cgi-bin/message/send` | 发送 text / textcard / markdown 消息 |
| POST | `/cgi-bin/user/getuserid` | 手机号查 userid |
| POST | `/cgi-bin/user/get_userid_by_email` | 邮箱查 userid |
| POST | `/cgi-bin/batch/userid_to_openuserid` | userid 转 open_userid |
| GET | `/cgi-bin/user/list` | 部门成员（演示数据） |
| GET | `/cgi-bin/user/simplelist` | 部门成员简版（演示数据） |
| GET | `/cgi-bin/user/get` | 用户详情（演示数据） |
| GET | `/cgi-bin/department/list` | 部门列表（演示数据） |
| POST | `/cgi-bin/service/get_corp_token` | 第三方应用 corp token |

> 只模拟**系统 → 平台**的出站方向。平台回调 AskForm 的事件、OAuth 授权页、公众号模板消息不在本服务范围内。

## Web 界面

- 顶部按 钉钉 / 飞书 / 企业微信 过滤，侧边栏是消息列表，右侧是详情
- 详情页提供：
  - **客户端预览**：按平台真实样式渲染，包括飞书卡片 / 富文本 / 任务、钉钉工作通知 / OA / 待办 / 图片、企微文本卡片 / Markdown / 图文
  - **原始请求**：调用方的 method、path、query、headers、body
  - **消息数据**：平台原始消息体
  - **响应**：返回给调用方的 JSON
- 新消息 2 秒轮询自动刷新，支持搜索、删除、清空、导出 JSON
- 支持撤回、任务完成、待办删除等状态回显

![设置](docs/ui-settings.png)

## Token 管理

设置页可以按平台配置：

- **Token 有效期**：默认 7200 秒（官方一致），可设置 60 秒等短有效期来测试刷新逻辑
- **严格校验**：开启后，过期、被吊销、不是本服务签发的 Token 会按官方错误码拒绝
  - 飞书：`99991661` / `99991663` / `99991677`
  - 钉钉：`40014`
  - 企业微信：`41001` / `40014` / `42001`
- **应用显示名称**：预览里展示的应用名，默认 `AskForm`

Token 管理弹窗可以看到已签发的 Token、剩余时间、过期时间，并支持：

- 单个吊销
- **让全部 Token 立即过期**（调用方需要重新获取 Token）

Token 自身携带签发 / 过期时间，所以服务重启后校验仍然有效；同时签发记录会保存到 `data/tokens.json`。

## 测试用配置

设置页还可以调整：

| 配置 | 默认 | 说明 |
|---|---|---|
| 最多保留消息条数 | 5000 | 内存中保留上限 |
| 消息持久化 | 开启 | 写入 `data/messages.jsonl` |
| 随机失败比例 | 0 | 0~1，平台接口随机返回 500 |
| 最小 / 最大延迟 | 0 / 0 | 平台接口随机延迟，用于测试超时与重试 |

设置立即生效，保存在 `data/settings.json`。

## 数据持久化

默认数据目录是内容根目录下的 `data/`，可用环境变量 `IMMOCK_DATA_DIR` 覆盖（Docker 中映射到 `/app/data`）：

```
data/
  settings.json      # 设置
  tokens.json        # 已签发 / 吊销的 Token
  messages.jsonl     # 消息记录（同 ID 后写覆盖先写）
  media/             # 钉钉上传的图片
```

IIS 应用池回收、容器重启后消息和图片仍然可以查看。若不需要持久化，可在设置中关闭“消息持久化”，并删除 `data/`。

## 部署

### IIS

前提：

- Windows Server / Windows 10+
- 安装 **.NET 8 Hosting Bundle**（包含 ASP.NET Core Module V2）
- 执行安装脚本的机器需要 .NET 8 SDK（用于 `dotnet publish`）；也可以在构建机发布后把输出目录拷贝到服务器

管理员 PowerShell：

```powershell
cd deploy\iis
.\Install-IMMock.ps1 -SiteName IMMock -Port 5080 -PhysicalPath C:\inetpub\IMMock
```

脚本会执行 `dotnet publish`、创建应用池（No Managed Code / AlwaysRunning / 关闭空闲回收）、创建站点并给 `data` 目录授权。卸载：

```powershell
.\Uninstall-IMMock.ps1 -SiteName IMMock -AppPool IMMockPool
```

也可以手动 `dotnet publish src/IMMock/IMMock.csproj -c Release -o <目录>`，把输出目录作为 IIS 站点根目录即可（发布时会自动生成 `web.config`）。
如果 AskForm 在另一台机器上，请确保防火墙放行站点端口，并用服务器内网 IP 配置 baseUrl。

### Docker

```bash
docker compose up -d --build
```

或：

```bash
docker build -t immock .
docker run -d --name immock -p 5080:8080 -v immock-data:/app/data immock
```

容器内监听 `8080`，数据目录 `/app/data`，时区默认 `Asia/Shanghai`（可在 compose 中修改）。
compose 默认使用命名卷 `immock-data`；如果想直接在宿主机查看 `messages.jsonl`，可以把 volume 改成 `./data:/app/data`，并确保该目录对容器内用户可写（Linux 下可能需要 `chmod 777 ./data` 或调整属主）。

## 冒烟测试

```bash
python scripts/smoke-test.py http://127.0.0.1:5080
```

覆盖 47 项：三家平台的取 token、发送各类消息、发送结果、用户查询、飞书任务、钉钉待办、图片上传、Token 过期拒绝、按时间自然过期、带前缀路由、管理接口等。

## 已知边界

- Token 是不透明随机串，不是可解密的 JWT；不校验真实 AppSecret / 签名
- 用户 ID 由手机号、邮箱、userid 哈希生成，同一输入稳定返回同一 ID，方便断言
- 钉钉免登码换 userid（`/topapi/v2/user/getuserinfo`）：**约定 `code` 即 userid**，原样作为 `result.userid` 返回，例如 `code=testcase01` 得到 `userid=testcase01`；返回的 `associated_unionid` 与 `/topapi/v2/user/get` 的 `unionid` 一致，便于串联测试。钉钉客户端授权页本身不模拟，本地测试时把 `code` 直接拼到回调 URL（如 `/usersys/FormPageScan?...&code=testcase01`）即可
- 企业微信的组织架构接口返回演示数据，仅用于让发送链路走通
- 平台回调（事件订阅）没有模拟
- 管理界面没有登录鉴权，**只应部署在内网测试环境**

## 目录结构

```
IMMock/
  src/IMMock/
    Program.cs
    App/                    # 配置、Token、消息仓库、媒体、摘要归一化
    Endpoints/              # 飞书 / 钉钉 / 企微 / 管理接口
    Infrastructure/         # 请求解析、响应封装、故障注入中间件
    wwwroot/                # 静态 Web 界面
  scripts/smoke-test.py     # 冒烟测试
  deploy/iis/               # IIS 安装 / 卸载脚本
  Dockerfile
  docker-compose.yml
```