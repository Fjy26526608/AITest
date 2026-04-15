namespace AITest.Models;

/// <summary>
/// MBUS 电子标签通信协议模型
/// 基于《网络协议说明V1.4》
/// </summary>
public class MbusProtocol
{
    /// <summary>
    /// 包头 - 固定为 0xA5
    /// </summary>
    public const byte HEADER = 0xA5;

    /// <summary>
    /// 当前协议版本
    /// </summary>
    public const byte VERSION = 0x13;

    /// <summary>
    /// 广播地址
    /// </summary>
    public const uint BROADCAST_ID = 0xFFFFFFFF;

    /// <summary>
    /// 功能码定义
    /// </summary>
    public enum FunctionCode : byte
    {
        // 上位机 -> 标签
        Order = 0x01,               // 订单（需应答）
        OrderNoAck = 0x41,          // 订单（无需应答）
        OrderComplete = 0x02,       // 订单完成
        SetId = 0x03,               // 设置ID
        CancelSetId = 0x04,         // 取消设置ID
        ReadId = 0x05,              // 读取标签ID
        Restart = 0x06,             // 重启标签
        SetBaudRate = 0x07,         // 设置波特率
        SendOrderNo = 0x08,         // 发送订单号（设备发送）
        SendString = 0x09,          // 发送字符串
        AisleLamp = 0x0B,           // 巷道灯
        DisplayString = 0x0C,       // 显示字符串（彩屏）
        SendGoodsInfo = 0x0D,       // 发送货品信息
        DisplayQrCode = 0x0F,      // 显示二维码

        // 标签 -> 上位机
        OrderAck = 0x81,           // 订单应答
        OrderFinish = 0x82,        // 订单完成（按钮触发）
        OrderUpdate = 0x8A,         // 订单数量更新
        SetIdAck = 0x83,            // 设置ID应答
        CancelSetIdAck = 0x84,     // 取消设置ID应答
        ReadIdAck = 0x85,           // 读取ID应答
        RestartAck = 0x86,          // 重启应答
        DisplayStringAck = 0x8C,   // 显示字符串应答
        SendGoodsInfoAck = 0x8D,   // 发送货品信息应答
        UploadButtonGoods = 0x8E,   // 上传按钮及货品信息
        DisplayQrCodeAck = 0x8F,   // 显示二维码应答
    }

    /// <summary>
    /// 解析功能码
    /// </summary>
    public static (bool fromDevice, bool needAck, byte func) ParseFunctionCode(byte code)
    {
        bool fromDevice = (code & 0x80) != 0;
        bool needAck = (code & 0x40) == 0;
        byte func = (byte)(code & 0x3F);
        return (fromDevice, needAck, func);
    }

    /// <summary>
    /// 构建功能码
    /// </summary>
    public static byte BuildFunctionCode(bool fromDevice, bool needAck, byte func)
    {
        byte code = (byte)(func & 0x3F);
        if (!needAck) code |= 0x40;
        if (fromDevice) code |= 0x80;
        return code;
    }

    /// <summary>
    /// 计算 CRC16 校验
    /// </summary>
    public static ushort Crc16(byte[] data, int offset, int length)
    {
        ushort crc = 0xFFFF;
        for (int i = offset; i < offset + length; i++)
        {
            crc ^= data[i];
            for (int j = 0; j < 8; j++)
            {
                if ((crc & 0x0001) != 0)
                    crc = (ushort)((crc >> 1) ^ 0xA001);
                else
                    crc >>= 1;
            }
        }
        return crc;
    }

    /// <summary>
    /// 构建数据帧
    /// </summary>
    public static byte[] BuildFrame(byte functionCode, uint deviceId, byte[]? data = null)
    {
        int dataLen = data?.Length ?? 0;
        int totalLen = 1 + 2 + 1 + 1 + 4 + dataLen + 2; // 包头 + 长度 + 版本 + 功能码 + 设备ID + 数据 + CRC

        byte[] frame = new byte[totalLen];
        int pos = 0;

        // 包头
        frame[pos++] = HEADER;

        // 长度（大端）
        int lenWithoutHeaderAndCrc = 2 + 1 + 1 + 4 + dataLen;
        frame[pos++] = (byte)((lenWithoutHeaderAndCrc >> 8) & 0xFF);
        frame[pos++] = (byte)(lenWithoutHeaderAndCrc & 0xFF);

        // 版本
        frame[pos++] = VERSION;

        // 功能码
        frame[pos++] = functionCode;

        // 设备ID（大端）
        frame[pos++] = (byte)((deviceId >> 24) & 0xFF);
        frame[pos++] = (byte)((deviceId >> 16) & 0xFF);
        frame[pos++] = (byte)((deviceId >> 8) & 0xFF);
        frame[pos++] = (byte)(deviceId & 0xFF);

        // 数据
        if (data != null && data.Length > 0)
        {
            Array.Copy(data, 0, frame, pos, data.Length);
            pos += data.Length;
        }

        // CRC16 校验（从长度开始到数据结束）
        ushort crc = Crc16(frame, 1, pos - 1);
        frame[pos++] = (byte)((crc >> 8) & 0xFF);
        frame[pos++] = (byte)(crc & 0xFF);

        return frame;
    }

    /// <summary>
    /// 解析数据帧
    /// </summary>
    public static (byte functionCode, uint deviceId, byte[] data, bool valid) ParseFrame(byte[] frame)
    {
        if (frame == null || frame.Length < 10)
            return (0, 0, Array.Empty<byte>(), false);

        try
        {
            int pos = 0;

            // 检查包头
            if (frame[pos++] != HEADER)
                return (0, 0, Array.Empty<byte>(), false);

            // 读取长度
            int len = (frame[pos++] << 8) | frame[pos++];

            // 检查帧长度是否足够
            int expectedTotalLen = 1 + 2 + len + 2; // 包头 + 长度字段 + 数据 + CRC
            if (frame.Length < expectedTotalLen)
            {
                // 数据不完整，返回部分解析结果
                return (0, 0, Array.Empty<byte>(), false);
            }

            // 版本
            byte version = frame[pos++];

            // 功能码
            byte funcCode = frame[pos++];

            // 设备ID
            uint deviceId = (uint)((frame[pos++] << 24) | (frame[pos++] << 16) | (frame[pos++] << 8) | frame[pos++]);

            // 数据
            int dataLen = len - 1 - 1 - 4; // 长度 - 版本 - 功能码 - 设备ID
            byte[] data;
            if (dataLen > 0 && pos + dataLen <= frame.Length - 2)
            {
                data = new byte[dataLen];
                Array.Copy(frame, pos, data, 0, dataLen);
                pos += dataLen;
            }
            else
            {
                data = Array.Empty<byte>();
            }

            // CRC 校验
            bool valid = false;
            if (pos + 1 < frame.Length)
            {
                ushort receivedCrc = (ushort)((frame[pos] << 8) | frame[pos + 1]);
                ushort calculatedCrc = Crc16(frame, 1, pos - 1);
                valid = receivedCrc == calculatedCrc;
            }

            return (funcCode, deviceId, data, valid);
        }
        catch
        {
            return (0, 0, Array.Empty<byte>(), false);
        }
    }
}

/// <summary>
/// 灯状态
/// </summary>
public class LampState
{
    /// <summary>
    /// 是否打开
    /// </summary>
    public bool IsOn { get; set; }

    /// <summary>
    /// 闪烁频率（单位100ms，0表示常亮）
    /// </summary>
    public byte BlinkFrequency { get; set; }

    /// <summary>
    /// 转换为字节
    /// </summary>
    public byte ToByte()
    {
        byte b = (byte)(BlinkFrequency & 0x7F);
        if (IsOn) b |= 0x80;
        return b;
    }

    /// <summary>
    /// 从字节解析
    /// </summary>
    public static LampState FromByte(byte b)
    {
        return new LampState
        {
            IsOn = (b & 0x80) != 0,
            BlinkFrequency = (byte)(b & 0x7F)
        };
    }
}

/// <summary>
/// 订单数据
/// </summary>
public class OrderData
{
    public LampState RedLamp { get; set; } = new();
    public LampState GreenLamp { get; set; } = new();
    public LampState BlueLamp { get; set; } = new();
    public ushort RedDisplay { get; set; }
    public ushort GreenDisplay { get; set; }

    /// <summary>
    /// 转换为字节数组
    /// </summary>
    public byte[] ToBytes()
    {
        return new byte[]
        {
            RedLamp.ToByte(),
            GreenLamp.ToByte(),
            BlueLamp.ToByte(),
            (byte)((RedDisplay >> 8) & 0xFF),
            (byte)(RedDisplay & 0xFF),
            (byte)((GreenDisplay >> 8) & 0xFF),
            (byte)(GreenDisplay & 0xFF)
        };
    }
}

/// <summary>
/// 货品信息
/// </summary>
public class GoodsInfo
{
    public byte Red { get; set; }
    public byte Green { get; set; }
    public byte Blue { get; set; }
    public ulong StockQuantity { get; set; }
    public uint PickQuantity { get; set; }
    public LampState RedLamp { get; set; } = new();
    public LampState GreenLamp { get; set; } = new();
    public LampState BlueLamp { get; set; } = new();

    /// <summary>
    /// 转换为字节数组
    /// </summary>
    public byte[] ToBytes()
    {
        var bytes = new List<byte>
        {
            Red,
            Green,
            Blue,
            (byte)((StockQuantity >> 56) & 0xFF),
            (byte)((StockQuantity >> 48) & 0xFF),
            (byte)((StockQuantity >> 40) & 0xFF),
            (byte)((StockQuantity >> 32) & 0xFF),
            (byte)((StockQuantity >> 24) & 0xFF),
            (byte)((StockQuantity >> 16) & 0xFF),
            (byte)((StockQuantity >> 8) & 0xFF),
            (byte)(StockQuantity & 0xFF),
            (byte)((PickQuantity >> 24) & 0xFF),
            (byte)((PickQuantity >> 16) & 0xFF),
            (byte)((PickQuantity >> 8) & 0xFF),
            (byte)(PickQuantity & 0xFF),
            RedLamp.ToByte(),
            GreenLamp.ToByte(),
            BlueLamp.ToByte()
        };
        return bytes.ToArray();
    }
}
