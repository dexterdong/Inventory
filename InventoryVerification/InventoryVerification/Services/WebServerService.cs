using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HttpMultipartParser;
using InventoryVerification.Shared.Models;
using InventoryVerification.Shared.Services;
using Microsoft.Maui.Storage;

namespace InventoryVerification.Services;

public class WebServerService
{
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;

    public List<InventorySheet> CurrentSheets { get; set; } = new();
    public string TemplateFilePath { get; set; } = "";

    public event Action<string>? OnFileUploaded;

    /// <summary>
    /// 启动局域网 HTTP 服务并恢复已有盘点数据。
    /// </summary>
    /// <param name="port">监听的端口号。</param>
    public void Start(int port = 8080)
    {
        _cts = new CancellationTokenSource();
        _listener = new HttpListener();
        _listener.Prefixes.Add($"http://*:{port}/");
        _listener.Start();

        // 启动服务时，如果内存为空，尝试从 MainPage 保存的公共文件加载上次的数据
        string mainSavePath = Path.Combine(FileSystem.AppDataDirectory, "inventory_state.json");
        if ((CurrentSheets == null || !CurrentSheets.Any()) && File.Exists(mainSavePath))
        {
            try
            {
                var json = File.ReadAllText(mainSavePath);
                var savedSheets = System.Text.Json.JsonSerializer.Deserialize<List<InventorySheet>>(json);
                if (savedSheets != null && savedSheets.Any())
                {
                    CurrentSheets = savedSheets;
                }
            }
            catch { /* 忽略加载失败 */ }
        }

        // 恢复原始 Excel 模板
        string savedTemplatePath = Path.Combine(FileSystem.AppDataDirectory, "template.xlsx");
        if (File.Exists(savedTemplatePath)) TemplateFilePath = savedTemplatePath;

        Task.Run(() => ListenLoop(_cts.Token));
    }

    /// <summary>
    /// 停止 HTTP 服务并释放监听资源。
    /// </summary>
    public void Stop()
    {
        _cts?.Cancel();
        _listener?.Stop();
        _listener?.Close();
    }

    /// <summary>
    /// 持续接收 HTTP 请求并分派到请求处理方法。
    /// </summary>
    /// <param name="token">用于取消监听循环的取消令牌。</param>
    private async Task ListenLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested && _listener != null && _listener.IsListening)
        {
            try
            {
                var context = await _listener.GetContextAsync();
                _ = Task.Run(() => HandleRequest(context), token);
            }
            catch { }
        }
    }

    /// <summary>
    /// 处理单个 HTTP 请求，包括页面、上传和下载操作。
    /// </summary>
    /// <param name="context">当前 HTTP 请求上下文。</param>
    private async Task HandleRequest(HttpListenerContext context)
    {
        var req = context.Request;
        var res = context.Response;

        try
        {
            // ================= 1. 首页 - 网页界面 =================
            if (req.HttpMethod == "GET" && req.Url?.AbsolutePath == "/")
            {
                string html = GetHtmlPage();
                byte[] buffer = Encoding.UTF8.GetBytes(html);
                res.ContentType = "text/html; charset=utf-8";
                res.ContentLength64 = buffer.Length;
                await res.OutputStream.WriteAsync(buffer, 0, buffer.Length);
            }
            // ================= 2. 上传 Excel 文件 =================
            else if (req.HttpMethod == "POST" && req.Url?.AbsolutePath == "/upload")
            {
                if (req.HasEntityBody)
                {
                    var parser = await MultipartFormDataParser.ParseAsync(req.InputStream, req.ContentEncoding);
                    var file = parser.Files.FirstOrDefault();

                    if (file != null)
                    {
                        TemplateFilePath = Path.Combine(FileSystem.AppDataDirectory, "template.xlsx");
                        using (var fileStream = File.Create(TemplateFilePath))
                        {
                            file.Data.CopyTo(fileStream);
                        }

                        var excelService = new ExcelInventoryService();
                        using var ms = new MemoryStream();
                        using (var fs = File.OpenRead(TemplateFilePath)) fs.CopyTo(ms);
                        ms.Position = 0;

                        CurrentSheets = excelService.ReadAll(ms);

                        // 删掉旧的进度文件，避免重启时加载了上一批的数据
                        string mainSavePath = Path.Combine(FileSystem.AppDataDirectory, "inventory_state.json");
                        if (File.Exists(mainSavePath)) { try { File.Delete(mainSavePath); } catch { } }

                        OnFileUploaded?.Invoke(file.FileName);

                        await SendResponse(res, "上传成功！请回到手机端查看数据。", "/");
                        return;
                    }
                }
                await SendResponse(res, "上传失败，未找到文件。", "/");
            }
            // ================= 3. 下载盘点结果 =================
            else if (req.HttpMethod == "GET" && req.Url?.AbsolutePath == "/download")
            {
                if (CurrentSheets == null || !CurrentSheets.Any() || string.IsNullOrEmpty(TemplateFilePath) || !File.Exists(TemplateFilePath))
                {
                    await SendResponse(res, "错误：手机端尚未导入盘点清单，或文件已被清理。", "/");
                    return;
                }

                using var templateStream = File.OpenRead(TemplateFilePath);
                using var outputStream = new MemoryStream();
                new ExcelInventoryService().WriteAll(templateStream, outputStream, CurrentSheets);

                byte[] fileBytes = outputStream.ToArray();
                res.ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
                res.AddHeader("Content-Disposition", "attachment; filename=result.xlsx");
                res.ContentLength64 = fileBytes.Length;
                await res.OutputStream.WriteAsync(fileBytes, 0, fileBytes.Length);
            }
            else
            {
                res.StatusCode = 404;
            }
        }
        catch (Exception ex)
        {
            try { await SendResponse(res, $"处理请求时发生错误: {ex.Message}", "/"); } catch { }
        }
        finally
        {
            res.OutputStream.Close();
        }
    }

    /// <summary>
    /// 生成盘点工作台首页 HTML 内容。
    /// </summary>
    /// <returns>包含状态、上传和下载入口的 HTML 页面。</returns>
    private string GetHtmlPage()
    {
        int totalCount = CurrentSheets?.Sum(s => s.TotalCount) ?? 0;
        int confirmedCount = CurrentSheets?.Sum(s => s.ConfirmedCount) ?? 0;
        int sheetCount = CurrentSheets?.Count ?? 0;

        string status = (CurrentSheets == null || !CurrentSheets.Any())
            ? "⚠️ 当前暂无清单"
            : $"✅ 已加载清单：共 {sheetCount} 个区域，{totalCount} 行数据，已盘 {confirmedCount} 行";

        return $@"
        <!DOCTYPE html>
        <html>
        <head>
            <meta charset='utf-8'>
            <meta name='viewport' content='width=device-width, initial-scale=1.0'>
            <title>简易盘库工作台</title>
            <style>
                body {{ font-family: Arial, sans-serif; margin: 40px; text-align: center; background-color: #f4f7f6; }}
                .card {{ background: white; padding: 30px; border-radius: 10px; box-shadow: 0 4px 8px rgba(0,0,0,0.1); max-width: 500px; margin: 0 auto; }}
                h2 {{ color: #333; }}
                .status {{ margin: 20px 0; padding: 15px; background: #eef2f5; border-radius: 5px; font-weight: bold; color: #555; }}
                .btn {{ background-color: #4CAF50; color: white; padding: 12px 24px; border: none; border-radius: 5px; cursor: pointer; font-size: 16px; text-decoration: none; display: block; width: 80%; margin: 15px auto; box-sizing: border-box; }}
                .btn:hover {{ background-color: #45a049; }}
                .btn-download {{ background-color: #008CBA; }}
                .btn-download:hover {{ background-color: #0073e6; }}
                .file-upload-wrapper {{ display: flex; flex-direction: column; align-items: center; justify-content: center; margin-bottom: 20px; }}
                input[type='file'] {{ display: none; }}
                .custom-file-btn {{ background-color: #e0e0e0; color: #333; padding: 10px 20px; border-radius: 5px; cursor: pointer; font-size: 14px; font-weight: bold; border: 1px solid #ccc; margin-bottom: 10px; }}
                .custom-file-btn:hover {{ background-color: #d0d0d0; }}
                .file-name {{ font-size: 14px; color: #666; word-break: break-all; line-height: 1.5; padding: 0 10px; }}
            </style>
        </head>
        <body>
            <div class='card'>
                <h2>📱 简易盘库工作台</h2>
                <div class='status'>{status}</div>
                
                <h3>📤 上传盘点清单</h3>
                <form action='/upload' method='post' enctype='multipart/form-data' id='uploadForm' onsubmit='handleUpload(event)'>
                    <div class='file-upload-wrapper'>
                        <input type='file' name='file' id='fileInput' accept='.xlsx' required onchange='updateFileName()'>
                        <label for='fileInput' class='custom-file-btn'>选择文件</label>
                        <div class='file-name' id='fileName'>未选择文件</div>
                    </div>
                    <button type='submit' id='submitBtn' class='btn'>上传 Excel</button>
                </form>
                
                <hr style='margin: 30px 0; border: 0; border-top: 1px solid #ddd;'>
                <h3>📥 下载盘点结果</h3>
                <a href='/download' id='downloadBtn' class='btn btn-download' onclick='handleDownload(event)'>下载结果 Excel</a>
            </div>
            <script>
                function updateFileName() {{
                    var input = document.getElementById('fileInput');
                    var fileNameDiv = document.getElementById('fileName');
                    if (input.files && input.files.length > 0) {{ fileNameDiv.textContent = input.files[0].name; }} 
                    else {{ fileNameDiv.textContent = '未选择文件'; }}
                }}

                // 防连点逻辑：上传
                function handleUpload(event) {{
                    var btn = document.getElementById('submitBtn');
                    if (btn.disabled) {{
                        event.preventDefault();
                        return false;
                    }}
                    btn.disabled = true;
                    btn.style.backgroundColor = '#cccccc';
                    btn.style.cursor = 'not-allowed';
                    btn.textContent = '⏳ 正在上传，请稍候...';
                    return true;
                }}

                // 防连点逻辑：下载
                function handleDownload(event) {{
                    var btn = document.getElementById('downloadBtn');
                    
                    if (btn.getAttribute('data-loading') === 'true') {{
                        event.preventDefault();
                        return false;
                    }}
                    
                    btn.setAttribute('data-loading', 'true');
                    btn.style.backgroundColor = '#cccccc';
                    btn.style.cursor = 'not-allowed';
                    btn.textContent = '⏳ 正在生成并下载...';
                    
                    setTimeout(function() {{
                        btn.setAttribute('data-loading', 'false');
                        btn.style.backgroundColor = '#008CBA';
                        btn.style.cursor = 'pointer';
                        btn.textContent = '下载结果 Excel';
                    }}, 9000);
                    
                    return true;
                }}
            </script>
        </body>
        </html>";
    }

    /// <summary>
    /// 向浏览器发送提示脚本并重定向到指定页面。
    /// </summary>
    /// <param name="res">当前 HTTP 响应。</param>
    /// <param name="message">提示消息。</param>
    /// <param name="redirectUrl">重定向地址。</param>
    private async Task SendResponse(HttpListenerResponse res, string message, string redirectUrl)
    {
        string html = $"<script>alert('{message}'); window.location.href='{redirectUrl}';</script>";
        byte[] buffer = Encoding.UTF8.GetBytes(html);
        res.ContentType = "text/html; charset=utf-8";
        res.ContentLength64 = buffer.Length;
        await res.OutputStream.WriteAsync(buffer, 0, buffer.Length);
    }
}