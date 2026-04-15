using System.IO.Ports;
using AITest.Models;

namespace AITest.Services;

/// <summary>
/// 串口服务 - 用于 MBUS 通信
/// </summary>
public class SerialPortService : IDisposable
{
    private SerialPort? _serialPort;
    private readonly List<byte> _receiveBuffer = new();
    private readonly object _lock = new();
    private bool _disposed;

    public event Action<byte[]>? OnDataReceived;
    public event Action<string>? OnError;
    public event Action? OnConnected;
    public event Action? OnDisconnected;

    public bool IsConnected => _serialPort?.IsOpen ?? false;
    public string? PortName => _serialPort?.PortName;

    /// <summary>
    /// 连接串口
    /// </summary>
    public bool Connect(string portName, int baudRate = 2400)
    {
        try
        {
            Disconnect();

            _serialPort = new SerialPort(portName, baudRate, Parity.None, 8, StopBits.One)
            {
                ReadTimeout = 1000,
                WriteTimeout = 1000
            };

            _serialPort.DataReceived += SerialPort_DataReceived;
            _serialPort.Open();

            OnConnected?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            OnError?.Invoke($"连接串口失败: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 断开连接
    /// </summary>
    public void Disconnect()
    {
        if (_serialPort != null)
        {
            if (_serialPort.IsOpen)
            {
                _serialPort.Close();
            }
            _serialPort.Dispose();
            _serialPort = null;
            OnDisconnected?.Invoke();
        }
    }

    /// <summary>
    /// 发送数据
    /// </summary>
    public bool Send(byte[] data)
    {
        if (_serialPort == null || !_serialPort.IsOpen)
        {
            OnError?.Invoke("串口未连接");
            return false;
        }

        try
        {
            _serialPort.Write(data, 0, data.Length);
            return true;
        }
        catch (Exception ex)
        {
            OnError?.Invoke($"发送失败: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 发送订单
    /// </summary>
    public bool SendOrder(uint deviceId, OrderData order, bool needAck = true)
    {
        var funcCode = needAck ? (byte)MbusProtocol.FunctionCode.Order : (byte)MbusProtocol.FunctionCode.OrderNoAck;
        var frame = MbusProtocol.BuildFrame(funcCode, deviceId, order.ToBytes());
        return Send(frame);
    }

    /// <summary>
    /// 发送订单完成
    /// </summary>
    public bool SendOrderComplete(params uint[] deviceIds)
    {
        var data = new List<byte>();
        foreach (var id in deviceIds)
        {
            data.Add((byte)((id >> 24) & 0xFF));
            data.Add((byte)((id >> 16) & 0xFF));
            data.Add((byte)((id >> 8) & 0xFF));
            data.Add((byte)(id & 0xFF));
        }
        var frame = MbusProtocol.BuildFrame((byte)MbusProtocol.FunctionCode.OrderComplete, 0, data.ToArray());
        // 订单完成帧特殊处理，设备ID在数据部分
        return Send(frame);
    }

    /// <summary>
    /// 读取标签ID
    /// </summary>
    public bool ReadTagId(bool pressButtonToAnswer = false)
    {
        var data = new byte[] { (byte)(pressButtonToAnswer ? 0x01 : 0x00) };
        var frame = MbusProtocol.BuildFrame((byte)MbusProtocol.FunctionCode.ReadId, MbusProtocol.BROADCAST_ID, data);
        return Send(frame);
    }

    /// <summary>
    /// 设置标签ID
    /// </summary>
    public bool SetTagId(uint newId, bool onlyUnset = false)
    {
        var data = new List<byte>
        {
            (byte)((newId >> 24) & 0xFF),
            (byte)((newId >> 16) & 0xFF),
            (byte)((newId >> 8) & 0xFF),
            (byte)(newId & 0xFF),
            (byte)(onlyUnset ? 0x01 : 0x00)
        };
        var frame = MbusProtocol.BuildFrame((byte)MbusProtocol.FunctionCode.SetId, MbusProtocol.BROADCAST_ID, data.ToArray());
        return Send(frame);
    }

    /// <summary>
    /// 重启标签
    /// </summary>
    public bool RestartTag(bool factoryReset = false)
    {
        var data = new byte[] { (byte)(factoryReset ? 0x01 : 0x00) };
        var frame = MbusProtocol.BuildFrame((byte)MbusProtocol.FunctionCode.Restart, MbusProtocol.BROADCAST_ID, data);
        return Send(frame);
    }

    /// <summary>
    /// 发送字符串显示（彩屏）
    /// </summary>
    public bool DisplayString(uint deviceId, byte stringNo, byte red, byte green, byte blue, string text)
    {
        var textBytes = System.Text.Encoding.UTF8.GetBytes(text);
        var data = new List<byte> { stringNo, red, green, blue };
        data.AddRange(textBytes);
        var frame = MbusProtocol.BuildFrame((byte)MbusProtocol.FunctionCode.DisplayString, deviceId, data.ToArray());
        return Send(frame);
    }

    /// <summary>
    /// 发送货品信息
    /// </summary>
    public bool SendGoodsInfo(uint deviceId, GoodsInfo info)
    {
        var frame = MbusProtocol.BuildFrame((byte)MbusProtocol.FunctionCode.SendGoodsInfo, deviceId, info.ToBytes());
        return Send(frame);
    }

    /// <summary>
    /// 显示二维码
    /// </summary>
    public bool DisplayQrCode(uint deviceId, ushort x, ushort y, byte foreR, byte foreG, byte foreB, 
        byte backR, byte backG, byte backB, ushort size, string content)
    {
        var contentBytes = System.Text.Encoding.UTF8.GetBytes(content);
        var data = new List<byte>
        {
            (byte)((x >> 8) & 0xFF), (byte)(x & 0xFF),
            (byte)((y >> 8) & 0xFF), (byte)(y & 0xFF),
            foreR, foreG, foreB,
            backR, backG, backB,
            (byte)((size >> 8) & 0xFF), (byte)(size & 0xFF)
        };
        data.AddRange(contentBytes);
        var frame = MbusProtocol.BuildFrame((byte)MbusProtocol.FunctionCode.DisplayQrCode, deviceId, data.ToArray());
        return Send(frame);
    }

    private void SerialPort_DataReceived(object sender, SerialDataReceivedEventArgs e)
    {
        if (_serialPort == null) return;

        try
        {
            var buffer = new byte[_serialPort.BytesToRead];
            _serialPort.Read(buffer, 0, buffer.Length);

            lock (_lock)
            {
                _receiveBuffer.AddRange(buffer);
                ProcessBuffer();
            }
        }
        catch (Exception ex)
        {
            OnError?.Invoke($"接收数据错误: {ex.Message}");
        }
    }

    private void ProcessBuffer()
    {
        while (_receiveBuffer.Count >= 10)
        {
            // 查找包头
            int headerIndex = _receiveBuffer.IndexOf(MbusProtocol.HEADER);
            if (headerIndex < 0)
            {
                _receiveBuffer.Clear();
                break;
            }

            // 移除包头之前的数据
            if (headerIndex > 0)
            {
                _receiveBuffer.RemoveRange(0, headerIndex);
            }

            if (_receiveBuffer.Count < 10) break;

            // 读取长度
            int len = (_receiveBuffer[1] << 8) | _receiveBuffer[2];
            int totalLen = 1 + 2 + len + 2; // 包头 + 长度字段 + 数据长度 + CRC

            if (_receiveBuffer.Count < totalLen) break;

            // 提取完整帧
            var frame = _receiveBuffer.Take(totalLen).ToArray();
            _receiveBuffer.RemoveRange(0, totalLen);

            OnDataReceived?.Invoke(frame);
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            Disconnect();
            _disposed = true;
        }
    }
}
