using System.Globalization;
using System.Text;

namespace TecGihan.ImsSd;

public sealed class ImsDevice(ISerialTransport transport) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ISerialTransport _transport = transport;
    private readonly Queue<byte> _received = new();
    public bool IsConnected => _transport.IsOpen;
    public DeviceStatus Status { get; private set; } = DeviceStatus.Idle;
    public string? SerialNumber { get; private set; }
    public string? Version { get; private set; }
    public DeviceInformation? Information { get; private set; }
    public DeviceSettings? Settings { get; private set; }
    public int FrequencyHz { get; private set; } = 100;
    public int MatomePc { get; private set; } = 10;
    public AccelerationRange AccelerationRange { get; private set; } = AccelerationRange.PlusMinus30G;
    public Calibration Calibration { get; private set; } = Calibration.Identity;

    public static IReadOnlyList<int> SupportedFrequencies { get; } = [1,2,5,10,20,50,100,200,500,1000];
    public static IReadOnlyList<int> SupportedMatomePc { get; } = [1,2,5,10,20,50,100];
    public async Task ConnectAsync(string portName, CancellationToken cancellationToken = default)
    {
        await _transport.OpenAsync(portName, cancellationToken);
        try { await RefreshAsync(cancellationToken); if (!IsSupportedFirmware(Version)) throw new ImsProtocolException($"Unsupported firmware '{Version ?? "unknown"}'; HighEnd firmware 2.2.0 or later is required."); }
        catch { await _transport.CloseAsync(); throw; }
    }
    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        if (!IsConnected) return;
        if (Status is DeviceStatus.Measure or DeviceStatus.ExternalTrigger) await StopMeasurementAsync(cancellationToken);
        await _transport.CloseAsync();
    }
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        SerialNumber = await GetValueAsync("GET_SERIAL", "SERIAL_", ct); Version = await GetValueAsync("GET_VERSION", "VERSION_", ct); Status = ParseStatus(await GetValueAsync("GET_STATUS", "STATUS_", ct));
        FrequencyHz = int.Parse(await GetValueAsync("GET_FREQUENCY", "FREQUENCY_", ct), CultureInfo.InvariantCulture); MatomePc = int.Parse(await GetValueAsync("GET_MATOME", "MATOME_", ct), CultureInfo.InvariantCulture);
        AccelerationRange = (AccelerationRange)int.Parse(await GetValueAsync("GET_ACC_RANGE", "ACC_RANGE_", ct), CultureInfo.InvariantCulture);
        var deviceType=await GetValueAsync("GET_TYPE", "TYPE_", ct); var model=await GetValueAsync("GET_MS_SD_MODEL", "MS_SD_MODEL_", ct); if(model!="1") throw new ImsProtocolException($"Unsupported IMS-SD model '{model}'; HighEnd (1) is required."); Information=new(SerialNumber,Version,deviceType,true);
    }
    public async Task<DeviceStatus> GetStatusAsync(CancellationToken ct=default)
    {
        Status=ParseStatus(await GetValueAsync("GET_STATUS","STATUS_",ct)); return Status;
    }
    public async Task<DeviceSettings> GetSettingsAsync(CancellationToken ct=default)
    {
        var s=new DeviceSettings(FrequencyHz,MatomePc,Int(await GetValueAsync("GET_MATOME_SD","MATOME_SD_",ct)),AccelerationRange,DecodeGyro(await GetValueAsync("GET_GYRO_RANGE","GYRO_RANGE_",ct)),Int(await GetValueAsync("GET_ICM_ACC_BW","ICM_ACC_BW_",ct)),Int(await GetValueAsync("GET_ICM_GYRO_BW","ICM_GYRO_BW_",ct)),Bool(await GetValueAsync("GET_SAVE_TO_FLASH","SAVE_TO_FLASH_",ct)),Bool(await GetValueAsync("GET_SD_EXIST","SD_EXIST_",ct)),await GetValueAsync("GET_HEADER","HEADER_",ct),Int(await GetValueAsync("GET_STEP_NUMBER","STEP_NUMBER_",ct)),Int(await GetValueAsync("GET_SAVE_TIME","SAVE_TIME_",ct)),Int(await GetValueAsync("GET_SAVE_INTERVAL","SAVE_INTERVAL_",ct)),Bool(await GetValueAsync("GET_SOC_MEAS_STOP_EN","SOC_MEAS_STOP_EN_",ct)),Int(await GetValueAsync("GET_MEAS_STOP_SOC","MEAS_STOP_SOC_",ct)),Bool(await GetValueAsync("GET_PWR_ON_ST_EN","PWR_ON_ST_EN_",ct)),await GetValueAsync("GET_ERROR","ERROR_",ct)); Settings=s; return s;
    }
    public async Task<Calibration> RefreshCalibrationAsync(CancellationToken ct=default)
    {
        var accPrf=await GetNumbersAsync("GET_ACC_PRF","ACC_PRF_",15,ct);var accZero=await GetNumbersAsync("GET_ACC_ZERO","ACC_ZERO_",15,ct);var ai=(int)AccelerationRange*3;
        var accItf=await GetNumbersAsync($"GET_ACC_ITF_{(int)AccelerationRange}","ACC_ITF_",9,ct);var gyroPrf=await GetNumbersAsync("GET_GYRO_PRF","GYRO_PRF_",18,ct);var gyroZero=await GetNumbersAsync("GET_GYRO_ZERO","GYRO_ZERO_",18,ct);var gyroItf=await GetNumbersAsync("GET_GYRO_ITF_5","GYRO_ITF_",9,ct);var gi=15;
        var magZero=await GetNumbersAsync("GET_MAG_ZERO","MAG_ZERO_",3,ct);var magPrf=await GetNumbersAsync("GET_MAG_PRF","MAG_PRF_",3,ct);_ = await GetNumbersAsync("GET_MAG_ITF","MAG_ITF_",9,ct);var offZero=await GetNumbersAsync("GET_MAG_OFFZERO","MAG_OFFZERO_",3,ct);var off=await GetNumbersAsync("GET_MAG_OFF","MAG_OFF_",3,ct);var fine=await GetNumbersAsync("GET_MAG_FINEOUT","MAG_FINEOUT_",3,ct);var sens=await GetNumbersAsync("GET_MAG_SENS","MAG_SENS_",3,ct);var gain=(await GetNumbersAsync("GET_MAG_GAINPARA","MAG_GAINPARA_",6,ct)).Select(x=>(int)x).ToArray();
        Calibration=new(accZero.Skip(ai).Take(3).ToArray(),accPrf.Skip(ai).Take(3).ToArray(),accItf,gyroZero.Skip(gi).Take(3).ToArray(),gyroPrf.Skip(gi).Take(3).ToArray(),gyroItf,magZero,magPrf,off,fine,sens,gain,offZero); return Calibration;
    }
    public async Task SetFrequencyAsync(int frequencyHz, CancellationToken ct = default) { if (!SupportedFrequencies.Contains(frequencyHz)) throw new ArgumentOutOfRangeException(nameof(frequencyHz)); await SetIdleAsync($"SET_FREQUENCY_{frequencyHz}", "SET_FREQUENCY_OK", ct); FrequencyHz=frequencyHz; }
    public async Task SetAccelerationRangeAsync(AccelerationRange range, CancellationToken ct = default) { await SetIdleAsync($"SET_ACC_RANGE_{(int)range}", "SET_ACC_RANGE_OK", ct); AccelerationRange=range; }
    public async Task SetGyroRangeAsync(int rangeDps = 4000, CancellationToken ct = default) { if (rangeDps != 4000) throw new ArgumentOutOfRangeException(nameof(rangeDps)); await SetIdleAsync("SET_GYRO_RANGE_5", "SET_GYRO_RANGE_OK", ct); }
    public async Task SetMatomePcAsync(int count, CancellationToken ct = default) { if (!SupportedMatomePc.Contains(count)) throw new ArgumentOutOfRangeException(nameof(count), $"Supported PC matome values are: {string.Join(", ", SupportedMatomePc)}."); await SetIdleAsync($"SET_MATOME_{count}", "SET_MATOME_OK",ct); MatomePc=count; }
    public Task SetSaveToFlashAsync(bool enabled, CancellationToken ct=default) => SetIdleAsync($"SET_SAVE_TO_FLASH_{(enabled?1:0)}","SET_SAVE_TO_FLASH_OK",ct);
    public Task SetAccelerometerBandwidthAsync(int code, CancellationToken ct=default) => SetBandwidthAsync("SET_ICM_ACC_BW",code,ct);
    public Task SetGyroscopeBandwidthAsync(int code, CancellationToken ct=default) => SetBandwidthAsync("SET_ICM_GYRO_BW",code,ct);
    public Task SetHeaderAsync(string header, CancellationToken ct=default) { if (header.Length is 0 or >5 || header.Any(c=>c>127)) throw new ArgumentException("Header must be 1-5 ASCII characters.",nameof(header)); return SetIdleAsync($"SET_HEADER_{header}","SET_HEADER_OK",ct); }
    public Task SetStepNumberAsync(int value,CancellationToken ct=default) { if(value is <0 or >999) throw new ArgumentOutOfRangeException(nameof(value)); return SetIdleAsync($"SET_STEP_NUMBER_{value}","SET_STEP_NUMBER_OK",ct); }
    public Task SetSaveTimeAsync(int seconds,CancellationToken ct=default) { if(seconds<1) throw new ArgumentOutOfRangeException(nameof(seconds)); return SetIdleAsync($"SET_SAVE_TIME_{seconds}","SET_SAVE_TIME_OK",ct); }
    public Task SetSaveIntervalAsync(int hours,CancellationToken ct=default) { if(hours<1) throw new ArgumentOutOfRangeException(nameof(hours)); return SetIdleAsync($"SET_SAVE_INTERVAL_{hours}","SET_SAVE_INTERVAL_OK",ct); }
    public Task SetLowBatteryStopAsync(bool enabled,CancellationToken ct=default) => SetIdleAsync($"SET_SOC_MEAS_STOP_EN_{(enabled?1:0)}","SET_SOC_MEAS_STOP_EN_OK",ct);
    public Task SetLowBatteryThresholdAsync(int percent,CancellationToken ct=default) { if(percent is <0 or >100) throw new ArgumentOutOfRangeException(nameof(percent)); return SetIdleAsync($"SET_MEAS_STOP_SOC_{percent}","SET_MEAS_STOP_SOC_OK",ct); }
    public async Task EnterExternalTriggerAsync(CancellationToken ct=default) { await EnsureIdleAsync(ct); await ExpectAsync("EXT","EXT_OK",ct); Status=DeviceStatus.ExternalTrigger; }
    public async Task SendTriggerAsync(CancellationToken ct=default) { if(Status!=DeviceStatus.ExternalTrigger) throw new ImsProtocolException("TRIG is allowed only in EXT status."); await ExpectAsync("TRIG","TRIG_OK",ct); Status=DeviceStatus.Measure; }
    public async Task StopMeasurementAsync(CancellationToken ct=default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await _transport.WriteAsync(Encoding.ASCII.GetBytes("STOP\n"),ct);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var expected=Encoding.ASCII.GetBytes("STOP_OK\n"); var matched=0; var buffer=new byte[256];
            try
            {
                while(true)
                {
                    int count;
                    try { count=await ReadIncomingAsync(buffer,timeout.Token); }
                    catch(TimeoutException) { timeout.Token.ThrowIfCancellationRequested(); continue; }
                    if(count==0) throw new ImsProtocolException("STOP: serial connection closed.");
                    for(var i=0;i<count;i++) { matched=buffer[i]==expected[matched] ? matched+1 : buffer[i]==expected[0] ? 1 : 0; if(matched==expected.Length) { for(var rest=i+1;rest<count;rest++)_received.Enqueue(buffer[rest]); goto StopReceived; } }
                }
            }
            catch(OperationCanceledException) when(!ct.IsCancellationRequested) { throw new TimeoutException("STOP: response timed out after 5.0s."); }
        StopReceived: ;
        }
        finally { _gate.Release(); }
        await GetStatusAsync(ct); if(Status!=DeviceStatus.Idle) throw new ImsProtocolException("STOP was acknowledged but device did not return to IDLE.");
    }
    public async Task<int> GetFileCountAsync(CancellationToken ct=default) => Int(await GetValueAsync("GET_FILE_COUNT","FILE_COUNT_",ct));
    public async Task<SdFileInfo> GetFileInfoAsync(int deviceIndex, CancellationToken ct=default) { if(deviceIndex<0)throw new ArgumentOutOfRangeException(nameof(deviceIndex));var p=(await GetValueAsync($"GET_FILE_INFO_{deviceIndex}","FILE_INFO_",ct)).Split(','); if(p.Length<7) throw new ImsProtocolException("Invalid FILE_INFO response."); return new(p[0],long.Parse(p[1],CultureInfo.InvariantCulture),new DateTime(int.Parse(p[2]),int.Parse(p[3]),int.Parse(p[4]),int.Parse(p[5]),int.Parse(p[6]),p.Length>7?int.Parse(p[7]):0)); }
    /// <summary>Lists SD files. The HighEnd firmware uses 1-based file indexes (confirmed on firmware 2.2.0).</summary>
    public async Task<IReadOnlyList<SdFileInfo>> ListFilesAsync(CancellationToken ct=default) { var count=await GetFileCountAsync(ct); var list=new List<SdFileInfo>(count); for(var index=1;index<=count;index++)list.Add(await GetFileInfoAsync(index,ct)); return list; }
    public Task DeleteFileAsync(string filename,CancellationToken ct=default) => ExpectAsync($"SET_FILE_REMOVE_{filename}","SET_FILE_REMOVE_OK",ct);
    public async Task DownloadFileAsync(string filename, Stream destination, CancellationToken ct=default)
    {
        await EnsureIdleAsync(ct); await ExpectAsync($"SET_START_LOAD_{filename}","SET_START_LOAD_OK",ct);
        try { while(true) { await SendOnlyAsync("LOAD_DATA",ct); var block=await ReadExactAsync(8194,ct,TimeSpan.FromSeconds(10)); var count=BitConverter.ToUInt16(block,0); if(count==0) break; if(count==ushort.MaxValue || count>8192) throw new ImsProtocolException("SD download failed or returned an invalid block length."); await destination.WriteAsync(block.AsMemory(2,count),ct); } }
        finally
        {
            var response=await CommandAsync("LOAD_STOP",ct,TimeSpan.FromSeconds(1));
            if(response is not ("LOAD_STOP_OK" or "SET_START_LOAD_OK")) throw new ImsProtocolException($"LOAD_STOP: unexpected response '{response}'.");
            await GetStatusAsync(ct); if(Status!=DeviceStatus.Idle) throw new ImsProtocolException("LOAD_STOP was acknowledged but device did not return to IDLE.");
        }
    }
    public async IAsyncEnumerable<EngineeringSample> ReadRealtimeAsync(TimeSpan? packetTimeout = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct=default) { var parser=new PacketParser(Calibration,FrequencyHz,MatomePc); var buffer=new byte[parser.PacketSize]; long n=0; var timeout=packetTimeout ?? TimeSpan.FromSeconds(2); while(!ct.IsCancellationRequested) { await ReadExactAsync(buffer,ct,timeout); foreach(var sample in parser.Parse(buffer,n++)) yield return sample; } }
    private async Task SetBandwidthAsync(string command,int code,CancellationToken ct) { if(code is <0 or >3) throw new ArgumentOutOfRangeException(nameof(code)); await SetIdleAsync($"{command}_{code}",$"{command}_OK",ct); }
    private async Task SetIdleAsync(string command,string expected,CancellationToken ct) { await EnsureIdleAsync(ct); await ExpectAsync(command,expected,ct); }
    private async Task EnsureIdleAsync(CancellationToken ct) { await GetStatusAsync(ct); if(Status!=DeviceStatus.Idle) throw new ImsProtocolException($"'{Status}' is not IDLE; settings cannot be changed."); }
    private async Task<string> GetValueAsync(string command,string prefix,CancellationToken ct) { var response=await CommandAsync(command,ct,TimeSpan.FromSeconds(1)); if(!response.StartsWith(prefix,StringComparison.Ordinal)) throw new ImsProtocolException($"{command}: unexpected response '{response}'."); return response[prefix.Length..]; }
    private async Task<double[]> GetNumbersAsync(string command,string prefix,int expectedCount,CancellationToken ct) { var numbers=(await GetValueAsync(command,prefix,ct)).Split(',').Select(x=>double.Parse(x,CultureInfo.InvariantCulture)).ToArray();if(numbers.Length!=expectedCount)throw new ImsProtocolException($"{command}: expected {expectedCount} values, got {numbers.Length}.");return numbers; }
    private async Task ExpectAsync(string command,string expected,CancellationToken ct,TimeSpan? timeout=null) { var response=await CommandAsync(command,ct,timeout??TimeSpan.FromSeconds(1)); if(response!=expected) throw new ImsProtocolException($"{command}: expected '{expected}', got '{response}'."); }
    private async Task SendOnlyAsync(string command,CancellationToken ct) { await _gate.WaitAsync(ct); try { await _transport.WriteAsync(Encoding.ASCII.GetBytes(command+"\n"),ct); } finally { _gate.Release(); } }
    private async Task<string> CommandAsync(string command,CancellationToken ct,TimeSpan timeout) { await _gate.WaitAsync(ct); try { await _transport.WriteAsync(Encoding.ASCII.GetBytes(command+"\n"),ct); var bytes=new List<byte>(); using var to=CancellationTokenSource.CreateLinkedTokenSource(ct); to.CancelAfter(timeout); var b=new byte[1]; while(true){int count;try{count=await ReadIncomingAsync(b,to.Token);}catch(TimeoutException){to.Token.ThrowIfCancellationRequested();continue;}if(count==0) throw new ImsProtocolException($"{command}: serial connection closed."); if(b[0]=='\n') return Encoding.ASCII.GetString(bytes.ToArray()).TrimEnd('\r'); bytes.Add(b[0]); if(bytes.Count>4096) throw new ImsProtocolException($"{command}: response exceeded 4096 bytes.");}} catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw new TimeoutException($"{command}: response timed out after {timeout.TotalSeconds:F1}s.");} finally {_gate.Release();} }
    private async Task<byte[]> ReadExactAsync(int count,CancellationToken ct,TimeSpan timeout) { var b=new byte[count]; await ReadExactAsync(b,ct,timeout); return b; }
    private async Task ReadExactAsync(Memory<byte> buffer,CancellationToken ct,TimeSpan timeout) { using var to=CancellationTokenSource.CreateLinkedTokenSource(ct); to.CancelAfter(timeout); var o=0; try { while(o<buffer.Length){int n;try{n=await ReadIncomingAsync(buffer[o..],to.Token);}catch(TimeoutException){to.Token.ThrowIfCancellationRequested();continue;} if(n==0) throw new ImsProtocolException("Serial connection closed during binary reception.");o+=n;} } catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw new TimeoutException($"Binary reception timed out after {timeout.TotalSeconds:F1}s.");} }
    private async ValueTask<int> ReadIncomingAsync(Memory<byte> buffer,CancellationToken ct)
    {
        if(_received.Count>0) { var count=Math.Min(buffer.Length,_received.Count); for(var i=0;i<count;i++)buffer.Span[i]=_received.Dequeue(); return count; }
        return await _transport.ReadAsync(buffer,ct);
    }
    private static DeviceStatus ParseStatus(string s) => s switch { "IDLE"=>DeviceStatus.Idle,"MEASURE"=>DeviceStatus.Measure,"EXT"=>DeviceStatus.ExternalTrigger,"LOAD_DATA"=>DeviceStatus.LoadData,"ERR"=>DeviceStatus.Error,_=>throw new ImsProtocolException($"Unknown device status '{s}'.")};
    private static int Int(string s)=>int.Parse(s,CultureInfo.InvariantCulture);
    private static bool Bool(string s)=>s switch { "0"=>false,"1"=>true,_=>throw new ImsProtocolException($"Expected 0 or 1, got '{s}'.") };
    private static int DecodeGyro(string code)=>code=="5"?4000:Int(code);
    private static bool IsSupportedFirmware(string? value) => System.Version.TryParse(value?.Replace("Ver.", "", StringComparison.OrdinalIgnoreCase), out var version) && version >= new System.Version(2, 2, 0);
    public async ValueTask DisposeAsync(){try{await DisconnectAsync();}finally{await _transport.DisposeAsync();_gate.Dispose();}}
}
