using System.Buffers.Binary;
using System.Globalization;
using System.IO.Ports;
using System.Runtime.CompilerServices;
using System.Text;

namespace TecGihan.ImsSd;

public enum DeviceStatus { Idle, Measure, ExternalTrigger, LoadData, Error }
public enum AccelerationRange { PlusMinus4G = 1, PlusMinus8G = 2, PlusMinus16G = 3, PlusMinus30G = 4 }
public sealed class ImsProtocolException(string message) : IOException(message);
public sealed record SerialPortInfo(string Name, string Description);
public sealed record SdFileInfo(string FileName, long Size, DateTime Timestamp);
public sealed record DeviceInformation(string SerialNumber, string FirmwareVersion, string DeviceType, bool IsHighEnd);
public sealed record DeviceSettings(int FrequencyHz, int MatomePc, int MatomeSd, AccelerationRange AccelerationRange, int GyroRangeDps, int AccelerometerBandwidthCode, int GyroscopeBandwidthCode, bool SaveToFlash, bool SdPresent, string Header, int StepNumber, int SaveTimeSeconds, int SaveIntervalHours, bool LowBatteryStopEnabled, int LowBatteryStopPercent, bool StartMeasurementOnPowerOn, string ErrorCode);
public sealed record RawSample(short AccX, short AccY, short AccZ, short GyroX, short GyroY, short GyroZ, short MagX, short MagY, short MagZ);
public sealed record EngineeringSample(double TimeSeconds, double AccXG, double AccYG, double AccZG, double GyroXDps, double GyroYDps, double GyroZDps, double MagXMicroTesla, double MagYMicroTesla, double MagZMicroTesla, ushort Soc, double TemperatureC);
public sealed record Calibration(double[] AccZero, double[] AccPrf, double[] AccItf, double[] GyroZero, double[] GyroPrf, double[] GyroItf, double[] MagZero, double[] MagPrf, double[] MagOff, double[] MagFineOutput, double[] MagSensitivity, int[] MagGainParameters, double[] MagOffZero)
{
    public static Calibration Identity { get; } = new([0,0,0],[1,1,1],[1,0,0,0,1,0,0,0,1],[0,0,0],[1,1,1],[1,0,0,0,1,0,0,0,1],[0,0,0],[1,1,1],[0,0,0],[0,0,0],[1,1,1],[127,127,127,127,127,127],[0,0,0]);
}

public interface ISerialTransport : IAsyncDisposable
{
    bool IsOpen { get; }
    ValueTask OpenAsync(string portName, CancellationToken cancellationToken);
    ValueTask CloseAsync();
    ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken);
    ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken);
    ValueTask DiscardBuffersAsync(CancellationToken cancellationToken);
}

public sealed class SerialPortTransport : ISerialTransport
{
    private SerialPort? _port;
    public bool IsOpen => _port?.IsOpen == true;
    public static IReadOnlyList<SerialPortInfo> GetAvailablePorts() => SerialPort.GetPortNames().Order().Select(p => new SerialPortInfo(p, p)).ToArray();
    public ValueTask OpenAsync(string portName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _port?.Dispose();
        _port = new SerialPort(portName, 921600, Parity.None, 8, StopBits.One) { Handshake = Handshake.RequestToSend, ReadTimeout = 1000, WriteTimeout = 1000, ReadBufferSize = 16384, WriteBufferSize = 4096 };
        _port.Open(); _port.DiscardInBuffer(); _port.DiscardOutBuffer(); return ValueTask.CompletedTask;
    }
    public ValueTask CloseAsync() { _port?.Close(); _port?.Dispose(); _port = null; return ValueTask.CompletedTask; }
    public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct) { if (_port?.BaseStream is not Stream s) throw new ImsProtocolException("Serial port is not open."); await s.WriteAsync(data, ct); await s.FlushAsync(ct); }
    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct)
    {
        if (_port is not { IsOpen: true } port) throw new ImsProtocolException("Serial port is not open.");
        ct.ThrowIfCancellationRequested();
        // SerialPort.BaseStream.ReadAsync does not reliably honor CancellationToken on Windows.
        // SerialPort.Read uses ReadTimeout, so callers can retry and honor their own cancellation safely.
        var readBuffer=new byte[buffer.Length];
        try
        {
            var count=await Task.Run(() => port.Read(readBuffer,0,readBuffer.Length),CancellationToken.None);
            readBuffer.AsMemory(0,count).CopyTo(buffer); return count;
        }
        catch(TimeoutException) { throw new TimeoutException("Serial read timed out."); }
    }
    public ValueTask DiscardBuffersAsync(CancellationToken ct) { ct.ThrowIfCancellationRequested(); if (_port?.IsOpen == true) { _port.DiscardInBuffer(); _port.DiscardOutBuffer(); } return ValueTask.CompletedTask; }
    public ValueTask DisposeAsync() => CloseAsync();
}

public sealed class PacketParser(Calibration calibration, int frequencyHz, int matomePc)
{
    public int PacketSize => 12 + 18 * MatomePc;
    public int MatomePc { get; } = matomePc is >= 1 and <= 1000 ? matomePc : throw new ArgumentOutOfRangeException(nameof(matomePc));
    public int FrequencyHz { get; } = frequencyHz > 0 ? frequencyHz : throw new ArgumentOutOfRangeException(nameof(frequencyHz));
    public IReadOnlyList<EngineeringSample> Parse(ReadOnlySpan<byte> packet, long packetIndex)
    {
        if (packet.Length != PacketSize) throw new ImsProtocolException($"Invalid packet length {packet.Length}; expected {PacketSize}.");
        if (!packet[..4].SequenceEqual(new byte[] { 0xAA, 0xAA, 0xAA, 0xAA }) || !packet[^4..].SequenceEqual(new byte[] { 0x55, 0x55, 0x55, 0x55 })) throw new ImsProtocolException("Invalid IMS-SD packet header or footer.");
        var temperature = BinaryPrimitives.ReadInt16LittleEndian(packet[4..]) / 333.87 + 21; var soc = BinaryPrimitives.ReadUInt16LittleEndian(packet[6..]);
        var result = new EngineeringSample[MatomePc];
        for (var i=0; i<MatomePc; i++) { var o=8+i*18; var raw = new RawSample(BinaryPrimitives.ReadInt16LittleEndian(packet[(o+2)..]), (short)-BinaryPrimitives.ReadInt16LittleEndian(packet[(o+4)..]), (short)-BinaryPrimitives.ReadInt16LittleEndian(packet[o..]), BinaryPrimitives.ReadInt16LittleEndian(packet[(o+8)..]), (short)-BinaryPrimitives.ReadInt16LittleEndian(packet[(o+10)..]), (short)-BinaryPrimitives.ReadInt16LittleEndian(packet[(o+6)..]), BinaryPrimitives.ReadInt16LittleEndian(packet[(o+14)..]), BinaryPrimitives.ReadInt16LittleEndian(packet[(o+16)..]), BinaryPrimitives.ReadInt16LittleEndian(packet[(o+12)..])); result[i] = Convert(raw, (packetIndex*MatomePc+i)/(double)FrequencyHz, soc, temperature); }
        return result;
    }
    private EngineeringSample Convert(RawSample r, double time, ushort soc, double temperature)
    {
        static double[] Apply(short x, short y, short z, double[] zero, double[] prf, double[] itf) { var a=(x-zero[0])*prf[0]; var b=(y-zero[1])*prf[1]; var c=(z-zero[2])*prf[2]; return [itf[0]*a+itf[1]*b+itf[2]*c,itf[3]*a+itf[4]*b+itf[5]*c,itf[6]*a+itf[7]*b+itf[8]*c]; }
        var a=Apply(r.AccX,r.AccY,r.AccZ,calibration.AccZero,calibration.AccPrf,calibration.AccItf); var g=Apply(r.GyroX,r.GyroY,r.GyroZ,calibration.GyroZero,calibration.GyroPrf,calibration.GyroItf);
        if (calibration.MagSensitivity.Any(s=>s==0)) throw new ImsProtocolException("Magnetic sensitivity contains zero.");
        var m=new[] {(calibration.MagFineOutput[0]*(calibration.MagOffZero[0]-calibration.MagOff[0])+r.MagX)/calibration.MagSensitivity[0]*100,(-calibration.MagFineOutput[1]*(calibration.MagOffZero[1]-calibration.MagOff[1])+r.MagY)/calibration.MagSensitivity[1]*100,(-calibration.MagFineOutput[2]*(calibration.MagOffZero[2]-calibration.MagOff[2])+r.MagZ)/calibration.MagSensitivity[2]*100};
        // AMI306 gain parameter order is XY, XZ, YX, YZ, ZX, ZY. m is already in µT.
        var gain=calibration.MagGainParameters;
        var mx=m[0]-m[1]/calibration.MagSensitivity[1]*(gain[2]-127)*calibration.MagSensitivity[0]/1000-m[2]/calibration.MagSensitivity[2]*(gain[4]-127)*calibration.MagSensitivity[0]/1000;
        var my=m[1]-m[0]/calibration.MagSensitivity[0]*(gain[0]-127)*calibration.MagSensitivity[1]/1000-m[2]/calibration.MagSensitivity[2]*(gain[5]-127)*calibration.MagSensitivity[1]/1000;
        var mz=m[2]-m[0]/calibration.MagSensitivity[0]*(gain[1]-127)*calibration.MagSensitivity[2]/1000-m[1]/calibration.MagSensitivity[1]*(gain[3]-127)*calibration.MagSensitivity[2]/1000;
        return new(time,a[0],a[1],a[2],g[0],g[1],g[2],mx*calibration.MagPrf[0]+calibration.MagZero[0],my*calibration.MagPrf[1]+calibration.MagZero[1],mz*calibration.MagPrf[2]+calibration.MagZero[2],soc,temperature);
    }
}
