using System.IO.Ports;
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
    private static readonly Dictionary<string, SerialPortService> _connections = new();
    private static readonly object _lock = new();

    /// <summary>
    /// 获取可用串口列表
    /// </summary>
    [HttpGet("ports")]
    public ActionResult<IEnumerable<string>> GetPorts()
    {
        var ports = SerialPort.GetPortNames();
        return Ok(ports);
    }

    /// <summary>
    /// 连接串口
    /// </summary>
    [HttpPost("connect")]
    public ActionResult Connect([FromBody] ConnectRequest request)
    {
        lock (_lock)
        {
            var connectionId = Guid.NewGuid().ToString("N");
            var service = new SerialPortService();
            
            service.OnDataReceived += data =>
            {
                var (funcCode, deviceId, payload, valid) = MbusProtocol.ParseFrame(data);
                var log = new
                {
                    Timestamp = DateTime.Now,
                    ConnectionId = connectionId,
                    RawData = BitConverter.ToString(data).Replace("-", " "),
                    FunctionCode = $"0x{funcCode:X2}",
                    DeviceId = deviceId,
                    Data = BitConverter.ToString(payload).Replace("-", " "),
                    Valid = valid
                };
                Console.WriteLine($"[MBUS RX] {System.Text.Json.JsonSerializer.Serialize(log)}");
            };

            service.OnError += error => Console.WriteLine($"[MBUS ERROR] {error}");

            if (!service.Connect(request.PortName, request.BaudRate))
            {
                return BadRequest(new { error = "连接失败" });
            }

            _connections[connectionId] = service;
            return Ok(new { connectionId, port = request.PortName, baudRate = request.BaudRate });
        }
    }

    /// <summary>
    /// 断开连接
    /// </summary>
    [HttpPost("disconnect/{connectionId}")]
    public ActionResult Disconnect(string connectionId)
    {
        lock (_lock)
        {
            if (_connections.TryGetValue(connectionId, out var service))
            {
                service.Disconnect();
                _connections.Remove(connectionId);
                return Ok(new { message = "已断开" });
            }
            return NotFound(new { error = "连接不存在" });
        }
    }

    /// <summary>
    /// 获取所有连接状态
    /// </summary>
    [HttpGet("connections")]
    public ActionResult GetConnections()
    {
        var list = _connections.Select(kv => new
        {
            connectionId = kv.Key,
            port = kv.Value.PortName,
            isConnected = kv.Value.IsConnected
        });
        return Ok(list);
    }

    /// <summary>
    /// 发送原始数据帧
    /// </summary>
    [HttpPost("send/raw/{connectionId}")]
    public ActionResult SendRaw(string connectionId, [FromBody] RawDataRequest request)
    {
        if (!_connections.TryGetValue(connectionId, out var service))
        {
            return NotFound(new { error = "连接不存在" });
        }

        var frame = MbusProtocol.BuildFrame(request.FunctionCode, request.DeviceId, request.Data);
        if (service.Send(frame))
        {
            return Ok(new { 
                message = "发送成功",
                frame = BitConverter.ToString(frame).Replace("-", " ")
            });
        }
        return BadRequest(new { error = "发送失败" });
    }

    /// <summary>
    /// 发送订单
    /// </summary>
    [HttpPost("send/order/{connectionId}")]
    public ActionResult SendOrder(string connectionId, [FromBody] OrderRequest request)
    {
        if (!_connections.TryGetValue(connectionId, out var service))
        {
            return NotFound(new { error = "连接不存在" });
        }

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

        if (service.Send(frame))
        {
            return Ok(new { message = "订单发送成功", frame = BitConverter.ToString(frame).Replace("-", " ") });
        }
        return BadRequest(new { error = "发送失败" });
    }

    /// <summary>
    /// 发送订单完成
    /// </summary>
    [HttpPost("send/ordercomplete/{connectionId}")]
    public ActionResult SendOrderComplete(string connectionId, [FromBody] OrderCompleteRequest request)
    {
        if (!_connections.TryGetValue(connectionId, out var service))
        {
            return NotFound(new { error = "连接不存在" });
        }

        var data = new List<byte>();
        foreach (var id in request.DeviceIds)
        {
            data.Add((byte)((id >> 24) & 0xFF));
            data.Add((byte)((id >> 16) & 0xFF));
            data.Add((byte)((id >> 8) & 0xFF));
            data.Add((byte)(id & 0xFF));
        }

        var frame = MbusProtocol.BuildFrame((byte)MbusProtocol.FunctionCode.OrderComplete, 0, data.ToArray());
        if (service.Send(frame))
        {
            return Ok(new { message = "订单完成发送成功", frame = BitConverter.ToString(frame).Replace("-", " ") });
        }
        return BadRequest(new { error = "发送失败" });
    }

    /// <summary>
    /// 读取标签ID
    /// </summary>
    [HttpPost("send/readid/{connectionId}")]
    public ActionResult ReadTagId(string connectionId, [FromBody] ReadIdRequest request)
    {
        if (!_connections.TryGetValue(connectionId, out var service))
        {
            return NotFound(new { error = "连接不存在" });
        }

        var data = new byte[] { (byte)(request.PressButtonToAnswer ? 0x01 : 0x00) };
        var frame = MbusProtocol.BuildFrame((byte)MbusProtocol.FunctionCode.ReadId, MbusProtocol.BROADCAST_ID, data);
        
        if (service.Send(frame))
        {
            return Ok(new { message = "读取ID命令发送成功", frame = BitConverter.ToString(frame).Replace("-", " ") });
        }
        return BadRequest(new { error = "发送失败" });
    }

    /// <summary>
    /// 设置标签ID
    /// </summary>
    [HttpPost("send/setid/{connectionId}")]
    public ActionResult SetTagId(string connectionId, [FromBody] SetIdRequest request)
    {
        if (!_connections.TryGetValue(connectionId, out var service))
        {
            return NotFound(new { error = "连接不存在" });
        }

        var data = new List<byte>
        {
            (byte)((request.NewId >> 24) & 0xFF),
            (byte)((request.NewId >> 16) & 0xFF),
            (byte)((request.NewId >> 8) & 0xFF),
            (byte)(request.NewId & 0xFF),
            (byte)(request.OnlyUnset ? 0x01 : 0x00)
        };

        var frame = MbusProtocol.BuildFrame((byte)MbusProtocol.FunctionCode.SetId, MbusProtocol.BROADCAST_ID, data.ToArray());
        
        if (service.Send(frame))
        {
            return Ok(new { message = "设置ID命令发送成功", frame = BitConverter.ToString(frame).Replace("-", " ") });
        }
        return BadRequest(new { error = "发送失败" });
    }

    /// <summary>
    /// 重启标签
    /// </summary>
    [HttpPost("send/restart/{connectionId}")]
    public ActionResult RestartTag(string connectionId, [FromBody] RestartRequest request)
    {
        if (!_connections.TryGetValue(connectionId, out var service))
        {
            return NotFound(new { error = "连接不存在" });
        }

        var data = new byte[] { (byte)(request.FactoryReset ? 0x01 : 0x00) };
        var frame = MbusProtocol.BuildFrame((byte)MbusProtocol.FunctionCode.Restart, MbusProtocol.BROADCAST_ID, data);
        
        if (service.Send(frame))
        {
            return Ok(new { message = "重启命令发送成功", frame = BitConverter.ToString(frame).Replace("-", " ") });
        }
        return BadRequest(new { error = "发送失败" });
    }

    /// <summary>
    /// 显示字符串（彩屏）
    /// </summary>
    [HttpPost("send/displaystring/{connectionId}")]
    public ActionResult DisplayString(string connectionId, [FromBody] DisplayStringRequest request)
    {
        if (!_connections.TryGetValue(connectionId, out var service))
        {
            return NotFound(new { error = "连接不存在" });
        }

        var textBytes = System.Text.Encoding.UTF8.GetBytes(request.Text);
        var data = new List<byte> { request.StringNo, request.Red, request.Green, request.Blue };
        data.AddRange(textBytes);

        var frame = MbusProtocol.BuildFrame((byte)MbusProtocol.FunctionCode.DisplayString, request.DeviceId, data.ToArray());
        
        if (service.Send(frame))
        {
            return Ok(new { message = "显示字符串命令发送成功", frame = BitConverter.ToString(frame).Replace("-", " ") });
        }
        return BadRequest(new { error = "发送失败" });
    }

    /// <summary>
    /// 发送货品信息
    /// </summary>
    [HttpPost("send/goodsinfo/{connectionId}")]
    public ActionResult SendGoodsInfo(string connectionId, [FromBody] GoodsInfoRequest request)
    {
        if (!_connections.TryGetValue(connectionId, out var service))
        {
            return NotFound(new { error = "连接不存在" });
        }

        var info = new GoodsInfo
        {
            Red = request.Red,
            Green = request.Green,
            Blue = request.Blue,
            StockQuantity = request.StockQuantity,
            PickQuantity = request.PickQuantity,
            RedLamp = new LampState { IsOn = request.RedLampOn, BlinkFrequency = request.RedLampBlink },
            GreenLamp = new LampState { IsOn = request.GreenLampOn, BlinkFrequency = request.GreenLampBlink },
            BlueLamp = new LampState { IsOn = request.BlueLampOn, BlinkFrequency = request.BlueLampBlink }
        };

        var frame = MbusProtocol.BuildFrame((byte)MbusProtocol.FunctionCode.SendGoodsInfo, request.DeviceId, info.ToBytes());
        
        if (service.Send(frame))
        {
            return Ok(new { message = "货品信息发送成功", frame = BitConverter.ToString(frame).Replace("-", " ") });
        }
        return BadRequest(new { error = "发送失败" });
    }

    /// <summary>
    /// 显示二维码
    /// </summary>
    [HttpPost("send/qrcode/{connectionId}")]
    public ActionResult DisplayQrCode(string connectionId, [FromBody] QrCodeRequest request)
    {
        if (!_connections.TryGetValue(connectionId, out var service))
        {
            return NotFound(new { error = "连接不存在" });
        }

        var contentBytes = System.Text.Encoding.UTF8.GetBytes(request.Content);
        var data = new List<byte>
        {
            (byte)((request.X >> 8) & 0xFF), (byte)(request.X & 0xFF),
            (byte)((request.Y >> 8) & 0xFF), (byte)(request.Y & 0xFF),
            request.ForeR, request.ForeG, request.ForeB,
            request.BackR, request.BackG, request.BackB,
            (byte)((request.Size >> 8) & 0xFF), (byte)(request.Size & 0xFF)
        };
        data.AddRange(contentBytes);

        var frame = MbusProtocol.BuildFrame((byte)MbusProtocol.FunctionCode.DisplayQrCode, request.DeviceId, data.ToArray());
        
        if (service.Send(frame))
        {
            return Ok(new { message = "二维码显示命令发送成功", frame = BitConverter.ToString(frame).Replace("-", " ") });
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

#region Request Models

public class ConnectRequest
{
    public string PortName { get; set; } = "";
    public int BaudRate { get; set; } = 2400;
}

public class RawDataRequest
{
    public byte FunctionCode { get; set; }
    public uint DeviceId { get; set; }
    public byte[]? Data { get; set; }
}

public class OrderRequest
{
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

public class OrderCompleteRequest
{
    public uint[] DeviceIds { get; set; } = Array.Empty<uint>();
}

public class ReadIdRequest
{
    public bool PressButtonToAnswer { get; set; }
}

public class SetIdRequest
{
    public uint NewId { get; set; }
    public bool OnlyUnset { get; set; }
}

public class RestartRequest
{
    public bool FactoryReset { get; set; }
}

public class DisplayStringRequest
{
    public uint DeviceId { get; set; }
    public byte StringNo { get; set; }
    public byte Red { get; set; }
    public byte Green { get; set; }
    public byte Blue { get; set; }
    public string Text { get; set; } = "";
}

public class GoodsInfoRequest
{
    public uint DeviceId { get; set; }
    public byte Red { get; set; }
    public byte Green { get; set; }
    public byte Blue { get; set; }
    public ulong StockQuantity { get; set; }
    public uint PickQuantity { get; set; }
    public bool RedLampOn { get; set; }
    public byte RedLampBlink { get; set; }
    public bool GreenLampOn { get; set; }
    public byte GreenLampBlink { get; set; }
    public bool BlueLampOn { get; set; }
    public byte BlueLampBlink { get; set; }
}

public class QrCodeRequest
{
    public uint DeviceId { get; set; }
    public ushort X { get; set; }
    public ushort Y { get; set; }
    public byte ForeR { get; set; }
    public byte ForeG { get; set; }
    public byte ForeB { get; set; }
    public byte BackR { get; set; }
    public byte BackG { get; set; }
    public byte BackB { get; set; }
    public ushort Size { get; set; } = 100;
    public string Content { get; set; } = "";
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

#endregion
