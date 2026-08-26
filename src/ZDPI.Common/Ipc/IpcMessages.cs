using System.Text.Json;
using System.Text.Json.Serialization;
using ZDPI.Common.Models;

namespace ZDPI.Common.Ipc;

public static class IpcConstants
{
    public const string PipeName = "ZDPI_Service_Pipe_v1";
}

public enum IpcCommandType
{
    Ping = 0,
    GetStatus = 1,
    Start = 2,
    Stop = 3,
    UpdateConfig = 4,
    GetStats = 5
}

public class IpcRequest
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public IpcCommandType Command { get; set; }
    public string? PayloadJson { get; set; }

    public static IpcRequest Create<T>(IpcCommandType command, T payload)
    {
        return new IpcRequest
        {
            Command = command,
            PayloadJson = JsonSerializer.Serialize(payload)
        };
    }

    public T? GetPayload<T>()
    {
        if (string.IsNullOrWhiteSpace(PayloadJson)) return default;
        return JsonSerializer.Deserialize<T>(PayloadJson);
    }
}

public class IpcResponse
{
    public string RequestId { get; set; } = string.Empty;
    public bool Success { get; set; }
    public string? ErrorMessage { get; set; }
    public string? DataJson { get; set; }

    public static IpcResponse Ok<T>(string requestId, T data)
    {
        return new IpcResponse
        {
            RequestId = requestId,
            Success = true,
            DataJson = JsonSerializer.Serialize(data)
        };
    }

    public static IpcResponse Ok(string requestId)
    {
        return new IpcResponse
        {
            RequestId = requestId,
            Success = true
        };
    }

    public static IpcResponse Fail(string requestId, string error)
    {
        return new IpcResponse
        {
            RequestId = requestId,
            Success = false,
            ErrorMessage = error
        };
    }

    public T? GetData<T>()
    {
        if (string.IsNullOrWhiteSpace(DataJson)) return default;
        return JsonSerializer.Deserialize<T>(DataJson);
    }
}
