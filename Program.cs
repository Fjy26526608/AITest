var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllers();
builder.Services.AddOpenApi();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// 静态文件
app.UseStaticFiles();

// 默认路由到 index.html
app.MapGet("/", () => Results.Redirect("/index.html"));

// API 路由
app.MapControllers();

app.Run();