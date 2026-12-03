using System.Text.Json;
using IMMock.App;
using IMMock.Endpoints;
using IMMock.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// 本地/Windows 直跑默认 5080；Docker 等环境通过 ASPNETCORE_URLS（或 HTTP_PORTS）覆盖。
if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS"))
    && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS"))
    && string.IsNullOrWhiteSpace(builder.Configuration["urls"]))
{
    builder.WebHost.UseUrls("http://0.0.0.0:5080");
}

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.PropertyNameCaseInsensitive = true;
    options.SerializerOptions.DefaultIgnoreCondition =
        System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull;
});

builder.Services.AddSingleton<MockSettingsStore>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddSingleton<MediaStore>();
builder.Services.AddSingleton<RequestStats>();
builder.Services.AddSingleton<MessageStore>();
builder.Services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<MessageStore>());

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

app.UseMiddleware<MockBehaviorMiddleware>();

// 管理接口是轮询读取的，禁止浏览器缓存
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api"))
        context.Response.Headers.CacheControl = "no-store";

    await next();
});

app.MapAdminEndpoints();
app.MapFeishuEndpoints();
app.MapDingTalkEndpoints();
app.MapWeComEndpoints();

app.Run();