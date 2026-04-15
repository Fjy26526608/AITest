using System.Net;
using System.Net.Sockets;
using AITest.Models;

namespace AITest.Services;

/// <summary>
/// Socket 服务端 - 用于 MBUS 通信
/// 设备作为客户端连接到此服务
/// </summary>
public class SocketServerService : IDisposable
{
    private TcpListener? _listener;
    private readonly Dictionary<string, ClientConnection> _clients = new();
    private readonly List<byte> _receiveBuffer = new();
    private readonly object _lock = new();
    private bool _disposed;
    private bool _isRunning;
    private int _port;
    private CancellationTokenSource? _cts;

    public event Action<ClientConnection>? OnClientConnected;
    public event Action<string>? OnClientDisconnected;
    public event Action<string, byte[]>? OnDataReceived;
    public event Action<string>? OnError;
    public event Action? OnServerStarted;
    public event Action? OnServerStopped;

    public bool IsRunning => _isRunning;
    public int Port => _port;
    public IReadOnlyDictionary<string, ClientConnection> Clients => _clients;

    /// <summary>
    /// 启动服务
    /// </summary>
    public async Task<bool> StartAsync(int port)
    {
        if (_isRunning)
        {
            Stop();
        }

        try
        {
            _port = port;
            _cts = new CancellationTokenSource();
            _listener = new TcpListener(IPAddress.Any, port);
            _listener.Start();
            _isRunning = true;

            OnServerStarted?.Invoke();

            // 开始接受连接
            _ = AcceptClientsAsync(_cts.Token);

            return true;
        }
        catch (Exception ex)
        {
            OnError?.Invoke($"启动服务失败: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 停止服务
    /// </summary>
    public void Stop()
    {
        if (!_isRunning) return;

        _isRunning = false;
        _cts?.Cancel();

        // 断开所有客户端
        lock (_lock)
        {
            foreach (var client in _clients.Values)
            {
                try { client.TcpClient?.Close(); } catch { }
            }
            _clients.Clear();
        }

        try { _listener?.Stop(); } catch { }
        _listener = null;

        OnServerStopped?.Invoke();
    }

    private async Task AcceptClientsAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested && _listener != null)
        {
            try
            {
                var tcpClient = await _listener.AcceptTcpClientAsync(token);
                var clientId = Guid.NewGuid().ToString("N")[..8];
                var endpoint = tcpClient.Client.RemoteEndPoint?.ToString() ?? "Unknown";

                var client = new ClientConnection
                {
                    Id = clientId,
                    TcpClient = tcpClient,
                    EndPoint = endpoint,
                    ConnectedAt = DateTime.Now
                };

                lock (_lock)
                {
                    _clients[clientId] = client;
                }

                OnClientConnected?.Invoke(client);

                // 开始接收数据
                _ = ReceiveDataAsync(client, token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                if (_isRunning)
                {
                    OnError?.Invoke($"接受连接错误: {ex.Message}");
                }
            }
        }
    }

    private async Task ReceiveDataAsync(ClientConnection client, CancellationToken token)
    {
        var buffer = new byte[4096];
        var stream = client.TcpClient?.GetStream();

        if (stream == null) return;

        try
        {
            // 设置读取超时，避免无限等待
            client.TcpClient!.ReceiveTimeout = 300000; // 5分钟
            
            while (!token.IsCancellationRequested && client.TcpClient?.Connected == true)
            {
                try
                {
                    var bytesRead = await stream.ReadAsync(buffer, token);
                    if (bytesRead == 0)
                    {
                        // 对方关闭连接
                        break;
                    }

                    var data = new byte[bytesRead];
                    Array.Copy(buffer, data, bytesRead);

                    OnDataReceived?.Invoke(client.Id, data);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (IOException)
                {
                    // 超时或连接问题
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            OnError?.Invoke($"客户端 {client.Id} 接收错误: {ex.Message}");
        }
        finally
        {
            DisconnectClient(client.Id);
        }
    }

    /// <summary>
    /// 断开指定客户端
    /// </summary>
    public void DisconnectClient(string clientId)
    {
        lock (_lock)
        {
            if (_clients.TryGetValue(clientId, out var client))
            {
                try { client.TcpClient?.Close(); } catch { }
                _clients.Remove(clientId);
                OnClientDisconnected?.Invoke(clientId);
            }
        }
    }

    /// <summary>
    /// 向指定客户端发送数据
    /// </summary>
    public bool SendToClient(string clientId, byte[] data)
    {
        ClientConnection? client;
        lock (_lock)
        {
            _clients.TryGetValue(clientId, out client);
        }

        if (client?.TcpClient?.Connected != true)
        {
            OnError?.Invoke($"客户端 {clientId} 未连接");
            return false;
        }

        try
        {
            var stream = client.TcpClient.GetStream();
            stream.Write(data, 0, data.Length);
            return true;
        }
        catch (Exception ex)
        {
            OnError?.Invoke($"发送失败: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 向所有客户端广播数据
    /// </summary>
    public void Broadcast(byte[] data)
    {
        List<string> clientIds;
        lock (_lock)
        {
            clientIds = _clients.Keys.ToList();
        }

        foreach (var clientId in clientIds)
        {
            SendToClient(clientId, data);
        }
    }

    /// <summary>
    /// 发送订单
    /// </summary>
    public bool SendOrder(string clientId, uint deviceId, OrderData order, bool needAck = true)
    {
        var funcCode = needAck ? (byte)MbusProtocol.FunctionCode.Order : (byte)MbusProtocol.FunctionCode.OrderNoAck;
        var frame = MbusProtocol.BuildFrame(funcCode, deviceId, order.ToBytes());
        return SendToClient(clientId, frame);
    }

    /// <summary>
    /// 发送订单完成
    /// </summary>
    public bool SendOrderComplete(string clientId, params uint[] deviceIds)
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
        return SendToClient(clientId, frame);
    }

    /// <summary>
    /// 读取标签ID
    /// </summary>
    public bool ReadTagId(string clientId, bool pressButtonToAnswer = false)
    {
        var data = new byte[] { (byte)(pressButtonToAnswer ? 0x01 : 0x00) };
        var frame = MbusProtocol.BuildFrame((byte)MbusProtocol.FunctionCode.ReadId, MbusProtocol.BROADCAST_ID, data);
        return SendToClient(clientId, frame);
    }

    /// <summary>
    /// 设置标签ID
    /// </summary>
    public bool SetTagId(string clientId, uint newId, bool onlyUnset = false)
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
        return SendToClient(clientId, frame);
    }

    /// <summary>
    /// 重启标签
    /// </summary>
    public bool RestartTag(string clientId, bool factoryReset = false)
    {
        var data = new byte[] { (byte)(factoryReset ? 0x01 : 0x00) };
        var frame = MbusProtocol.BuildFrame((byte)MbusProtocol.FunctionCode.Restart, MbusProtocol.BROADCAST_ID, data);
        return SendToClient(clientId, frame);
    }

    /// <summary>
    /// 显示字符串（彩屏）
    /// </summary>
    public bool DisplayString(string clientId, uint deviceId, byte stringNo, byte red, byte green, byte blue, string text)
    {
        var textBytes = System.Text.Encoding.UTF8.GetBytes(text);
        var data = new List<byte> { stringNo, red, green, blue };
        data.AddRange(textBytes);
        var frame = MbusProtocol.BuildFrame((byte)MbusProtocol.FunctionCode.DisplayString, deviceId, data.ToArray());
        return SendToClient(clientId, frame);
    }

    /// <summary>
    /// 发送货品信息
    /// </summary>
    public bool SendGoodsInfo(string clientId, uint deviceId, GoodsInfo info)
    {
        var frame = MbusProtocol.BuildFrame((byte)MbusProtocol.FunctionCode.SendGoodsInfo, deviceId, info.ToBytes());
        return SendToClient(clientId, frame);
    }

    /// <summary>
    /// 显示二维码
    /// </summary>
    public bool DisplayQrCode(string clientId, uint deviceId, ushort x, ushort y, 
        byte foreR, byte foreG, byte foreB,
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
        return SendToClient(clientId, frame);
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            Stop();
            _cts?.Dispose();
            _disposed = true;
        }
    }
}

/// <summary>
/// 客户端连接信息
/// </summary>
public class ClientConnection
{
    public string Id { get; set; } = "";
    public TcpClient? TcpClient { get; set; }
    public string EndPoint { get; set; } = "";
    public DateTime ConnectedAt { get; set; }
    public bool IsConnected => TcpClient?.Connected ?? false;
}
