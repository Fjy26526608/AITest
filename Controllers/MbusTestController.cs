using AITest.Models;
using AITest.Services;

namespace AITest.Controllers;

using Microsoft.AspNetCore.Mvc;

/// <summary>
/// MBUS 协议测试工具 API
/// </summary>
[ApiController]
[Route("api/[controller]")]
public class MbusTestController : ControllerBase
{
    private static readonly SocketServerService _server = new();
    private static readonly List<ReceivedMessage> _messageLog = new();
    private static readonly object _lock = new();
    private static bool _initialized = false;

    // 静态构造函数，确保事件只订阅一次
    static MbusTestController()
    {
        _server.OnClientConnected += client =>
        {
            Console.WriteLine($"[MBUS] 客户端连接: {client.Id} ({client.EndPoint})");
        };

        _server.OnClientDisconnected += clientId =>
        {
            Console.WriteLine($"[MBUS] 客户端断开: {clientId}");
        };

        _server.OnDataReceived += (clientId, data) =>
        {
            try
            {
                var (funcCode, deviceId, payload, valid) = MbusProtocol.ParseFrame(data);
                var (fromDevice, needAck, func) = MbusProtocol.ParseFunctionCode(funcCode);

                var msg = new ReceivedMessage
                {
                    Timestamp = DateTime.Now,
                    ClientId = clientId,
                    RawHex = BitConverter.ToString(data).Replace("-", " "),
                    FunctionCode = $"0x{funcCode:X2}",
                    Function = func.ToString(),
                    FromDevice = fromDevice,
                    NeedAck = needAck,
                    DeviceId = deviceId,
                    DataHex = BitConverter.ToString(payload).Replace("-", " "),
                    CrcValid = valid
                };

                lock (_lock)
                {
                    _messageLog.Add(msg);
                    if (_messageLog.Count > 100) _messageLog.RemoveAt(0);
                }

                Console.WriteLine($"[MBUS RX] Client={clientId} Func=0x{funcCode:X2} Device={deviceId} Data={BitConverter.ToString(payload).Replace("-", " ")}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[MBUS RX ERROR] {ex.Message}");
            }
        };

        _server.OnError += error => Console.WriteLine($"[MBUS ERROR] {error}");
    }

    public MbusTestController()
    {
        // 构造函数现在为空，事件订阅在静态构造函数中完成
    }

    /// <summary>
    /// 获取服务器状态
    /// </summary>
    [HttpGet("status")]
    public ActionResult GetStatus()
    {
        return Ok(new
        {
            isRunning = _server.IsRunning,
            port = _server.Port,
            clientCount = _server.Clients.Count,
            clients = _server.Clients.Values.Select(c => new
            {
                id = c.Id,
                endPoint = c.EndPoint,
                connectedAt = c.ConnectedAt,
                isConnected = c.IsConnected
            })
        });
    }

    /// <summary>
    /// 启动服务器
    /// </summary>
    [HttpPost("start")]
    public async Task<ActionResult> Start([FromBody] StartRequest request)
    {
        if (_server.IsRunning)
        {
            return BadRequest(new { error = "服务器已在运行" });
        }

        var success = await _server.StartAsync(request.Port);
        if (success)
        {
            return Ok(new { message = "服务器启动成功", port = request.Port });
        }
        return BadRequest(new { error = "启动失败" });
    }

    /// <summary>
    /// 停止服务器
    /// </summary>
    [HttpPost("stop")]
    public ActionResult Stop()
    {
        _server.Stop();
        return Ok(new { message = "服务器已停止" });
    }

    /// <summary>
    /// 断开指定客户端
    /// </summary>
    [HttpPost("client/{clientId}/disconnect")]
    public ActionResult DisconnectClient(string clientId)
    {
        _server.DisconnectClient(clientId);
        return Ok(new { message = "已断开客户端" });
    }

    /// <summary>
    /// 获取消息日志
    /// </summary>
    [HttpGet("messages")]
    public ActionResult GetMessages([FromQuery] int count = 50)
    {
        lock (_lock)
        {
            var messages = _messageLog.TakeLast(count).ToList();
            return Ok(messages);
        }
    }

    /// <summary>
    /// 清空消息日志
    /// </summary>
    [HttpPost("messages/clear")]
    public ActionResult ClearMessages()
    {
        lock (_lock)
        {
            _messageLog.Clear();
        }
        return Ok(new { message = "已清空" });
    }

    /// <summary>
    /// 发送原始数据帧
    /// </summary>
    [HttpPost("send/raw")]
    public ActionResult SendRaw([FromBody] SendRawRequest request)
    {
        var frame = MbusProtocol.BuildFrame(request.FunctionCode, request.DeviceId, request.Data);
        if (_server.SendToClient(request.ClientId, frame))
        {
            return Ok(new { message = "发送成功", frame = BitConverter.ToString(frame).Replace("-", " ") });
        }
        return BadRequest(new { error = "发送失败" });
    }

    /// <summary>
    /// 发送订单
    /// </summary>
    [HttpPost("send/order")]
    public ActionResult SendOrder([FromBody] SendOrderRequest request)
    {
        var order = new OrderData
        {
            RedLamp = new LampState { IsOn = request.RedOn, BlinkFrequency = request.RedBlink },
            GreenLamp = new LampState { IsOn = request.GreenOn, BlinkFrequency = request.GreenBlink },
            BlueLamp = new LampState { IsOn = request.BlueOn, BlinkFrequency = request.BlueBlink },
            RedDisplay = request.RedDisplay,
            GreenDisplay = request.GreenDisplay
        };

        var frame = MbusProtocol.BuildFrame(
            request.NeedAck ? (byte)MbusProtocol.FunctionCode.Order : (byte)MbusProtocol.FunctionCode.OrderNoAck,
            request.DeviceId,
            order.ToBytes()
        );

        if (_server.SendToClient(request.ClientId, frame))
        {
            return Ok(new { message = "发送成功", frame = BitConverter.ToString(frame).Replace("-", " ") });
        }
        return BadRequest(new { error = "发送失败" });
    }

    /// <summary>
    /// 发送订单完成
    /// </summary>
    [HttpPost("send/ordercomplete")]
    public ActionResult SendOrderComplete([FromBody] SendOrderCompleteRequest request)
    {
        var data = new List<byte>();
        foreach (var id in request.DeviceIds)
        {
            data.Add((byte)((id >> 24) & 0xFF));
            data.Add((byte)((id >> 16) & 0xFF));
            data.Add((byte)((id >> 8) & 0xFF));
            data.Add((byte)(id & 0xFF));
        }

        var frame = MbusProtocol.BuildFrame((byte)MbusProtocol.FunctionCode.OrderComplete, 0, data.ToArray());
        if (_server.SendToClient(request.ClientId, frame))
        {
            return Ok(new { message = "发送成功", frame = BitConverter.ToString(frame).Replace("-", " ") });
        }
        return BadRequest(new { error = "发送失败" });
    }

    /// <summary>
    /// 读取标签ID
    /// </summary>
    [HttpPost("send/readid")]
    public ActionResult ReadTagId([FromBody] ReadIdRequest request)
    {
        if (_server.ReadTagId(request.ClientId, request.PressButtonToAnswer))
        {
            return Ok(new { message = "发送成功" });
        }
        return BadRequest(new { error = "发送失败" });
    }

    /// <summary>
    /// 设置标签ID
    /// </summary>
    [HttpPost("send/setid")]
    public ActionResult SetTagId([FromBody] SetIdRequest request)
    {
        if (_server.SetTagId(request.ClientId, request.NewId, request.OnlyUnset))
        {
            return Ok(new { message = "发送成功" });
        }
        return BadRequest(new { error = "发送失败" });
    }

    /// <summary>
    /// 取消设置ID
    /// </summary>
    [HttpPost("send/cancelsetid")]
    public ActionResult CancelSetId([FromBody] CancelSetIdRequest request)
    {
        var frame = MbusProtocol.BuildFrame((byte)MbusProtocol.FunctionCode.CancelSetId, MbusProtocol.BROADCAST_ID);
        if (_server.SendToClient(request.ClientId, frame))
        {
            return Ok(new { message = "发送成功" });
        }
        return BadRequest(new { error = "发送失败" });
    }

    /// <summary>
    /// 重启标签
    /// </summary>
    [HttpPost("send/restart")]
    public ActionResult RestartTag([FromBody] RestartRequest request)
    {
        if (_server.RestartTag(request.ClientId, request.FactoryReset))
        {
            return Ok(new { message = "发送成功" });
        }
        return BadRequest(new { error = "发送失败" });
    }

    /// <summary>
    /// 设置波特率
    /// </summary>
    [HttpPost("send/baudrate")]
    public ActionResult SetBaudRate([FromBody] SetBaudRateRequest request)
    {
        var data = new List<byte>
        {
            (byte)((request.BaudRate >> 24) & 0xFF),
            (byte)((request.BaudRate >> 16) & 0xFF),
            (byte)((request.BaudRate >> 8) & 0xFF),
            (byte)(request.BaudRate & 0xFF),
            0x08, // 数据位
            0x00, // 校验位
            0x01  // 停止位
        };
        var frame = MbusProtocol.BuildFrame((byte)MbusProtocol.FunctionCode.SetBaudRate, MbusProtocol.BROADCAST_ID, data.ToArray());
        if (_server.SendToClient(request.ClientId, frame))
        {
            return Ok(new { message = "发送成功" });
        }
        return BadRequest(new { error = "发送失败" });
    }

    /// <summary>
    /// 显示字符串（彩屏）
    /// </summary>
    [HttpPost("send/displaystring")]
    public ActionResult DisplayString([FromBody] DisplayStringRequest request)
    {
        if (_server.DisplayString(request.ClientId, request.DeviceId, request.StringNo, request.Red, request.Green, request.Blue, request.Text))
        {
            return Ok(new { message = "发送成功" });
        }
        return BadRequest(new { error = "发送失败" });
    }

    /// <summary>
    /// 发送货品信息
    /// </summary>
    [HttpPost("send/goodsinfo")]
    public ActionResult SendGoodsInfo([FromBody] SendGoodsInfoRequest request)
    {
        var info = new GoodsInfo
        {
            Red = request.ColorRed,
            Green = request.ColorGreen,
            Blue = request.ColorBlue,
            StockQuantity = request.StockQuantity,
            PickQuantity = request.PickQuantity,
            RedLamp = new LampState { IsOn = request.RedLampOn, BlinkFrequency = request.RedLampBlink },
            GreenLamp = new LampState { IsOn = request.GreenLampOn, BlinkFrequency = request.GreenLampBlink },
            BlueLamp = new LampState { IsOn = request.BlueLampOn, BlinkFrequency = request.BlueLampBlink }
        };

        if (_server.SendGoodsInfo(request.ClientId, request.DeviceId, info))
        {
            return Ok(new { message = "发送成功" });
        }
        return BadRequest(new { error = "发送失败" });
    }

    /// <summary>
    /// 显示二维码
    /// </summary>
    [HttpPost("send/qrcode")]
    public ActionResult DisplayQrCode([FromBody] DisplayQrCodeRequest request)
    {
        if (_server.DisplayQrCode(request.ClientId, request.DeviceId, request.X, request.Y,
            request.ForeR, request.ForeG, request.ForeB,
            request.BackR, request.BackG, request.BackB, request.Size, request.Content))
        {
            return Ok(new { message = "发送成功" });
        }
        return BadRequest(new { error = "发送失败" });
    }

    /// <summary>
    /// 巷道灯
    /// </summary>
    [HttpPost("send/aislelamp")]
    public ActionResult SendAisleLamp([FromBody] SendAisleLampRequest request)
    {
        var data = new List<byte>
        {
            new LampState { IsOn = request.RedOn, BlinkFrequency = request.RedBlink }.ToByte(),
            new LampState { IsOn = request.GreenOn, BlinkFrequency = request.GreenBlink }.ToByte(),
            new LampState { IsOn = request.BlueOn, BlinkFrequency = request.BlueBlink }.ToByte(),
            0x00, 0x00, // 预留
            0x00, 0x00  // 预留
        };

        var frame = MbusProtocol.BuildFrame((byte)MbusProtocol.FunctionCode.AisleLamp, request.DeviceId, data.ToArray());
        if (_server.SendToClient(request.ClientId, frame))
        {
            return Ok(new { message = "发送成功", frame = BitConverter.ToString(frame).Replace("-", " ") });
        }
        return BadRequest(new { error = "发送失败" });
    }

    /// <summary>
    /// 解析数据帧
    /// </summary>
    [HttpPost("parse")]
    public ActionResult ParseFrame([FromBody] ParseRequest request)
    {
        try
        {
            var bytes = request.HexString.Split(new[] { ' ', '-' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(h => Convert.ToByte(h, 16))
                .ToArray();

            var (funcCode, deviceId, data, valid) = MbusProtocol.ParseFrame(bytes);
            var (fromDevice, needAck, func) = MbusProtocol.ParseFunctionCode(funcCode);

            return Ok(new
            {
                rawHex = BitConverter.ToString(bytes).Replace("-", " "),
                functionCode = $"0x{funcCode:X2}",
                function = func.ToString(),
                fromDevice,
                needAck,
                deviceId,
                deviceIdHex = $"0x{deviceId:X8}",
                data = BitConverter.ToString(data).Replace("-", " "),
                crcValid = valid
            });
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = $"解析失败: {ex.Message}" });
        }
    }

    /// <summary>
    /// 构建数据帧
    /// </summary>
    [HttpPost("build")]
    public ActionResult BuildFrame([FromBody] BuildRequest request)
    {
        try
        {
            byte[]? data = null;
            if (!string.IsNullOrEmpty(request.DataHex))
            {
                data = request.DataHex.Split(new[] { ' ', '-' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(h => Convert.ToByte(h, 16))
                    .ToArray();
            }

            var frame = MbusProtocol.BuildFrame(request.FunctionCode, request.DeviceId, data);
            return Ok(new
            {
                frame = BitConverter.ToString(frame).Replace("-", " "),
                length = frame.Length
            });
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = $"构建失败: {ex.Message}" });
        }
    }
}

#region Request/Response Models

public class StartRequest
{
    public int Port { get; set; } = 9000;
}

public class SendRawRequest
{
    public string ClientId { get; set; } = "";
    public byte FunctionCode { get; set; }
    public uint DeviceId { get; set; }
    public byte[]? Data { get; set; }
}

public class SendOrderRequest
{
    public string ClientId { get; set; } = "";
    public uint DeviceId { get; set; }
    public bool NeedAck { get; set; } = true;
    public bool RedOn { get; set; }
    public byte RedBlink { get; set; }
    public bool GreenOn { get; set; }
    public byte GreenBlink { get; set; }
    public bool BlueOn { get; set; }
    public byte BlueBlink { get; set; }
    public ushort RedDisplay { get; set; }
    public ushort GreenDisplay { get; set; }
}

public class SendOrderCompleteRequest
{
    public string ClientId { get; set; } = "";
    public uint[] DeviceIds { get; set; } = Array.Empty<uint>();
}

public class ReadIdRequest
{
    public string ClientId { get; set; } = "";
    public bool PressButtonToAnswer { get; set; }
}

public class SetIdRequest
{
    public string ClientId { get; set; } = "";
    public uint NewId { get; set; }
    public bool OnlyUnset { get; set; }
}

public class CancelSetIdRequest
{
    public string ClientId { get; set; } = "";
}

public class RestartRequest
{
    public string ClientId { get; set; } = "";
    public bool FactoryReset { get; set; }
}

public class SetBaudRateRequest
{
    public string ClientId { get; set; } = "";
    public uint BaudRate { get; set; } = 2400;
}

public class DisplayStringRequest
{
    public string ClientId { get; set; } = "";
    public uint DeviceId { get; set; }
    public byte StringNo { get; set; }
    public byte Red { get; set; } = 128;
    public byte Green { get; set; } = 128;
    public byte Blue { get; set; } = 128;
    public string Text { get; set; } = "";
}

public class SendGoodsInfoRequest
{
    public string ClientId { get; set; } = "";
    public uint DeviceId { get; set; }
    public byte ColorRed { get; set; }
    public byte ColorGreen { get; set; }
    public byte ColorBlue { get; set; }
    public ulong StockQuantity { get; set; }
    public uint PickQuantity { get; set; }
    public bool RedLampOn { get; set; }
    public byte RedLampBlink { get; set; }
    public bool GreenLampOn { get; set; }
    public byte GreenLampBlink { get; set; }
    public bool BlueLampOn { get; set; }
    public byte BlueLampBlink { get; set; }
}

public class DisplayQrCodeRequest
{
    public string ClientId { get; set; } = "";
    public uint DeviceId { get; set; }
    public ushort X { get; set; }
    public ushort Y { get; set; }
    public byte ForeR { get; set; } = 0;
    public byte ForeG { get; set; } = 0;
    public byte ForeB { get; set; } = 0;
    public byte BackR { get; set; } = 255;
    public byte BackG { get; set; } = 255;
    public byte BackB { get; set; } = 255;
    public ushort Size { get; set; } = 100;
    public string Content { get; set; } = "";
}

public class SendAisleLampRequest
{
    public string ClientId { get; set; } = "";
    public uint DeviceId { get; set; }
    public bool RedOn { get; set; }
    public byte RedBlink { get; set; }
    public bool GreenOn { get; set; }
    public byte GreenBlink { get; set; }
    public bool BlueOn { get; set; }
    public byte BlueBlink { get; set; }
}

public class ParseRequest
{
    public string HexString { get; set; } = "";
}

public class BuildRequest
{
    public byte FunctionCode { get; set; }
    public uint DeviceId { get; set; }
    public string? DataHex { get; set; }
}

public class ReceivedMessage
{
    public DateTime Timestamp { get; set; }
    public string ClientId { get; set; } = "";
    public string RawHex { get; set; } = "";
    public string FunctionCode { get; set; } = "";
    public string Function { get; set; } = "";
    public bool FromDevice { get; set; }
    public bool NeedAck { get; set; }
    public uint DeviceId { get; set; }
    public string DataHex { get; set; } = "";
    public bool CrcValid { get; set; }
}

#endregion
