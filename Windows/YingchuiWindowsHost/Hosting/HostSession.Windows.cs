using YingchuiWindowsHost.Protocol;

namespace YingchuiWindowsHost.Hosting;

public sealed partial class HostSession
{
    private async Task DesktopWindowsAsync(WireMessage request, CancellationToken token)
    {
        var response = WireMessage.Create(request.Kind, request.Id);
        try
        {
            if (request.Kind == "windowMove")
            {
                if (stream?.CaptureTargetID != "native" || !Guid.TryParse(request.Text("streamID"), out var id) || id != stream.ID)
                    throw new InvalidDataException("请先切换到 iPad 原生屏，或等待当前画面连接就绪");
                string action = request.RequiredText("detail");
                if (action is not ("bringToPad" or "restore")) throw new InvalidDataException("窗口操作无效");
                await host.WindowTransfer.MoveAsync(request.RequiredText("windowID"), action == "restore", token);
            }
            response["desktopWindows"] = host.WindowTransfer.List().Select(window => new {
                id = window.ID, title = window.Title, isOnPad = window.IsOnPad, canRestore = window.CanRestore
            }).ToArray();
            response["accepted"] = true;
        }
        catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
        { response["accepted"] = false; response["errorMessage"] = error.Message; host.Log.Write("窗口操作失败：" + error.Message); }
        await SendAsync(response);
    }
}
