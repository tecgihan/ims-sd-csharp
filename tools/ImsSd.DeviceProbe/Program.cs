using TecGihan.ImsSd;

if (args.Length == 0) return Usage();
if (args[0].Equals("ports", StringComparison.OrdinalIgnoreCase))
{
    foreach (var serialPort in SerialPortTransport.GetAvailablePorts()) Console.WriteLine($"{serialPort.Name}\t{serialPort.Description}");
    return 0;
}
if (args[0].Equals("bin-to-csv", StringComparison.OrdinalIgnoreCase) && args.Length == 3)
{
    await BinToCsvConverter.ConvertAsync(args[1], args[2]); return 0;
}
if (args[0].Equals("stop", StringComparison.OrdinalIgnoreCase) && args.Length == 2)
{
    await using var transport=new SerialPortTransport(); await transport.OpenAsync(args[1],CancellationToken.None);
    await using var stoppingDevice=new ImsDevice(transport); await stoppingDevice.StopMeasurementAsync();
    Console.WriteLine("STOP_OK; STATUS_IDLE"); return 0;
}
if (args.Length < 2) return Usage();
var command=args[0].ToLowerInvariant(); var port=args[1];
await using var device=new ImsDevice(new SerialPortTransport());
await device.ConnectAsync(port);
switch(command)
{
    case "info": Console.WriteLine(device.Information); break;
    case "status": Console.WriteLine(await device.GetStatusAsync()); break;
    case "settings": Console.WriteLine(await device.GetSettingsAsync()); break;
    case "calibration": PrintCalibration(await device.RefreshCalibrationAsync()); break;
    case "file-count": Console.WriteLine(await device.GetFileCountAsync()); break;
    case "file-info" when args.Length==3: Console.WriteLine(await device.GetFileInfoAsync(int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture))); break;
    case "files": foreach(var file in await device.ListFilesAsync()) Console.WriteLine($"{file.FileName}\t{file.Size}\t{file.Timestamp:O}"); break;
    case "delete" when args.Length==3: await device.DeleteFileAsync(args[2]); Console.WriteLine($"DELETED {args[2]}"); break;
    case "download" when args.Length==4:
        await using(var output=File.Create(args[3])) await device.DownloadFileAsync(args[2],output);
        break;
    case "record-pc" when args.Length==4: await new ImsRecorder(device).RecordPcWithoutSdSavingAsync(args[2],Seconds(args[3])); break;
    case "record-pc-config" when args.Length==6: await RecordPcWithTemporaryStreamSettingsAsync(device,args[2],int.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture),int.Parse(args[4], System.Globalization.CultureInfo.InvariantCulture),null,Seconds(args[5])); break;
    case "record-pc-range-config" when args.Length==7: await RecordPcWithTemporaryStreamSettingsAsync(device,args[2],int.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture),int.Parse(args[4], System.Globalization.CultureInfo.InvariantCulture),ParseAccelerationRange(args[5]),Seconds(args[6])); break;
    case "record-pc-ext" when args.Length==5: await new ImsRecorder(device).RecordPcWithExternalTriggerWithoutSdSavingAsync(args[2],Seconds(args[3]),Seconds(args[4])); break;
    case "record-sd" when args.Length==3: await new ImsRecorder(device).RecordSdAsync(Seconds(args[2])); break;
    case "record-sd-config" when args.Length==6: await new ImsRecorder(device).RecordSdWithTemporarySettingsAsync(args[2],int.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture),int.Parse(args[4], System.Globalization.CultureInfo.InvariantCulture),Seconds(args[5])); break;
    case "record-sd-ext-config" when args.Length==7: await new ImsRecorder(device).RecordSdWithExternalTriggerTemporarySettingsAsync(args[2],int.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture),int.Parse(args[4], System.Globalization.CultureInfo.InvariantCulture),Seconds(args[5]),Seconds(args[6])); break;
    case "record-sd-ext" when args.Length==4: await new ImsRecorder(device).RecordSdWithExternalTriggerAsync(Seconds(args[2]),Seconds(args[3])); break;
    case "settings-sweep" when args.Length==2: await VerifySettingsSweepAsync(device); break;
    case "bandwidth-sweep" when args.Length==2: await VerifyBandwidthSweepAsync(device); break;
    case "idle-guard" when args.Length==2: await VerifyIdleGuardAsync(device); break;
    default: return Usage();
}
return 0;

static TimeSpan Seconds(string value)
{
    if(!double.TryParse(value,System.Globalization.CultureInfo.InvariantCulture,out var seconds) || seconds<=0 || seconds>3600) throw new ArgumentOutOfRangeException(nameof(value),"Timeout must be between 0 and 3600 seconds.");
    return TimeSpan.FromSeconds(seconds);
}
static AccelerationRange ParseAccelerationRange(string value)
{
    if (!int.TryParse(value,System.Globalization.CultureInfo.InvariantCulture,out var code) || !Enum.IsDefined((AccelerationRange)code)) throw new ArgumentOutOfRangeException(nameof(value),"Acceleration range must be 1 (±4G), 2 (±8G), 3 (±16G), or 4 (±30G).");
    return (AccelerationRange)code;
}
static int Usage()
{
    Console.Error.WriteLine("Usage: ports | stop COMx | info COMx | status COMx | settings COMx | calibration COMx | file-count COMx | file-info COMx index | files COMx | delete COMx file.bin | download COMx file.bin output.bin | bin-to-csv input.bin output.csv");
    Console.Error.WriteLine("Hardware operations: settings-sweep COMx (checks all frequencies/ranges and PC matome values, then restores settings) | bandwidth-sweep COMx (checks all sensor bandwidth codes, then restores settings) | idle-guard COMx (verifies settings are rejected during EXT, then stops) | record-pc COMx output.csv seconds (temporarily disables and restores SD saving) | record-pc-ext COMx output.csv seconds triggerTimeout (temporarily disables and restores SD saving) | record-sd COMx maxSeconds | record-sd-config COMx header step saveSeconds completionTimeout (restores settings) | record-sd-ext-config COMx header step saveSeconds triggerTimeout completionTimeout (restores settings) | record-sd-ext COMx triggerTimeout maxSeconds");
    return 2;
}
static async Task RecordPcWithTemporaryStreamSettingsAsync(ImsDevice device, string csvPath, int frequencyHz, int matomePc, AccelerationRange? accelerationRange, TimeSpan duration)
{
    var original = await device.GetSettingsAsync();
    await device.GetStatusAsync();
    if (device.Status != DeviceStatus.Idle) throw new ImsProtocolException($"'{device.Status}' is not IDLE; PC recording cannot be armed.");

    Exception? recordingFailure = null;
    try
    {
        if (original.FrequencyHz != frequencyHz) await device.SetFrequencyAsync(frequencyHz);
        if (original.MatomePc != matomePc) await device.SetMatomePcAsync(matomePc);
        if (accelerationRange is { } range && original.AccelerationRange != range) await device.SetAccelerationRangeAsync(range);
        await new ImsRecorder(device).RecordPcWithoutSdSavingAsync(csvPath, duration);
    }
    catch (Exception ex)
    {
        recordingFailure = ex;
    }

    Exception? restoreFailure = null;
    try
    {
        if (original.FrequencyHz != frequencyHz) await device.SetFrequencyAsync(original.FrequencyHz);
        if (original.MatomePc != matomePc) await device.SetMatomePcAsync(original.MatomePc);
        if (accelerationRange is not null && original.AccelerationRange != accelerationRange) await device.SetAccelerationRangeAsync(original.AccelerationRange);
        var restored = await device.GetSettingsAsync();
        if (restored.FrequencyHz != original.FrequencyHz || restored.MatomePc != original.MatomePc || restored.AccelerationRange != original.AccelerationRange)
            throw new ImsProtocolException("PC recording did not restore the original stream settings.");
    }
    catch (Exception ex)
    {
        restoreFailure = ex;
    }

    if (recordingFailure is not null && restoreFailure is not null) throw new AggregateException("PC recording failed and stream-setting restoration also failed.", recordingFailure, restoreFailure);
    if (recordingFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(recordingFailure).Throw();
    if (restoreFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(restoreFailure).Throw();
}

static async Task VerifySettingsSweepAsync(ImsDevice device)
{
    var original = await device.GetSettingsAsync();
    Exception? testFailure = null;
    try
    {
        foreach (var frequencyHz in ImsDevice.SupportedFrequencies)
        {
            await device.SetFrequencyAsync(frequencyHz);
            if ((await device.GetSettingsAsync()).FrequencyHz != frequencyHz) throw new ImsProtocolException($"Frequency readback mismatch: expected {frequencyHz} Hz.");
        }
        foreach (var range in Enum.GetValues<AccelerationRange>())
        {
            await device.SetAccelerationRangeAsync(range);
            if ((await device.GetSettingsAsync()).AccelerationRange != range) throw new ImsProtocolException($"Acceleration range readback mismatch: expected {range}.");
        }
        foreach (var matomePc in ImsDevice.SupportedMatomePc)
        {
            await device.SetMatomePcAsync(matomePc);
            if ((await device.GetSettingsAsync()).MatomePc != matomePc) throw new ImsProtocolException($"PC matome readback mismatch: expected {matomePc}.");
        }
    }
    catch (Exception ex)
    {
        testFailure = ex;
    }

    Exception? restoreFailure = null;
    try
    {
        await device.SetFrequencyAsync(original.FrequencyHz);
        await device.SetAccelerationRangeAsync(original.AccelerationRange);
        await device.SetMatomePcAsync(original.MatomePc);
        var restored = await device.GetSettingsAsync();
        if (restored.FrequencyHz != original.FrequencyHz || restored.AccelerationRange != original.AccelerationRange || restored.MatomePc != original.MatomePc)
            throw new ImsProtocolException("Settings sweep did not restore the original frequency, acceleration range, and PC matome values.");
    }
    catch (Exception ex)
    {
        restoreFailure = ex;
    }

    if (testFailure is not null && restoreFailure is not null) throw new AggregateException("Settings sweep failed and restoration also failed.", testFailure, restoreFailure);
    if (testFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(testFailure).Throw();
    if (restoreFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(restoreFailure).Throw();
    Console.WriteLine("SETTINGS_SWEEP_OK; SETTINGS_RESTORED");
}
static async Task VerifyBandwidthSweepAsync(ImsDevice device)
{
    var original = await device.GetSettingsAsync();
    Exception? testFailure = null;
    try
    {
        await device.SetGyroRangeAsync();
        if ((await device.GetSettingsAsync()).GyroRangeDps != 4000) throw new ImsProtocolException("Gyroscope range readback mismatch: expected 4000 dps.");
        for (var bandwidthCode = 0; bandwidthCode <= 3; bandwidthCode++)
        {
            await device.SetAccelerometerBandwidthAsync(bandwidthCode);
            if ((await device.GetSettingsAsync()).AccelerometerBandwidthCode != bandwidthCode) throw new ImsProtocolException($"Accelerometer bandwidth readback mismatch: expected {bandwidthCode}.");
            await device.SetGyroscopeBandwidthAsync(bandwidthCode);
            if ((await device.GetSettingsAsync()).GyroscopeBandwidthCode != bandwidthCode) throw new ImsProtocolException($"Gyroscope bandwidth readback mismatch: expected {bandwidthCode}.");
        }
    }
    catch (Exception ex)
    {
        testFailure = ex;
    }

    Exception? restoreFailure = null;
    try
    {
        await device.SetAccelerometerBandwidthAsync(original.AccelerometerBandwidthCode);
        await device.SetGyroscopeBandwidthAsync(original.GyroscopeBandwidthCode);
        var restored = await device.GetSettingsAsync();
        if (restored.AccelerometerBandwidthCode != original.AccelerometerBandwidthCode || restored.GyroscopeBandwidthCode != original.GyroscopeBandwidthCode)
            throw new ImsProtocolException("Bandwidth sweep did not restore the original bandwidth settings.");
    }
    catch (Exception ex)
    {
        restoreFailure = ex;
    }

    if (testFailure is not null && restoreFailure is not null) throw new AggregateException("Bandwidth sweep failed and restoration also failed.", testFailure, restoreFailure);
    if (testFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(testFailure).Throw();
    if (restoreFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(restoreFailure).Throw();
    Console.WriteLine("BANDWIDTH_SWEEP_OK; SETTINGS_RESTORED");
}
static async Task VerifyIdleGuardAsync(ImsDevice device)
{
    Exception? testFailure = null;
    try
    {
        await device.EnterExternalTriggerAsync();
        try
        {
            await device.SetFrequencyAsync(device.FrequencyHz);
            throw new ImsProtocolException("A setting change was accepted while the device was in EXT status.");
        }
        catch (ImsProtocolException ex) when (ex.Message.Contains("not IDLE", StringComparison.Ordinal))
        {
        }
    }
    catch (Exception ex)
    {
        testFailure = ex;
    }

    Exception? stopFailure = null;
    if (device.Status is DeviceStatus.ExternalTrigger or DeviceStatus.Measure)
    {
        try { await device.StopMeasurementAsync(); }
        catch (Exception ex) { stopFailure = ex; }
    }

    if (testFailure is not null && stopFailure is not null) throw new AggregateException("IDLE guard test failed and STOP also failed.", testFailure, stopFailure);
    if (testFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(testFailure).Throw();
    if (stopFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(stopFailure).Throw();
    Console.WriteLine("IDLE_GUARD_OK; STOP_OK; STATUS_IDLE");
}
static void PrintCalibration(Calibration c)
{
    static string Values(IEnumerable<double> values) => string.Join(',', values.Select(v => v.ToString("G17", System.Globalization.CultureInfo.InvariantCulture)));
    Console.WriteLine($"AccZero={Values(c.AccZero)}"); Console.WriteLine($"AccPrf={Values(c.AccPrf)}"); Console.WriteLine($"AccItf={Values(c.AccItf)}");
    Console.WriteLine($"GyroZero={Values(c.GyroZero)}"); Console.WriteLine($"GyroPrf={Values(c.GyroPrf)}"); Console.WriteLine($"GyroItf={Values(c.GyroItf)}");
    Console.WriteLine($"MagZero={Values(c.MagZero)}"); Console.WriteLine($"MagPrf={Values(c.MagPrf)}"); Console.WriteLine($"MagOff={Values(c.MagOff)}"); Console.WriteLine($"MagFineOutput={Values(c.MagFineOutput)}"); Console.WriteLine($"MagSensitivity={Values(c.MagSensitivity)}"); Console.WriteLine($"MagGainParameters={string.Join(',',c.MagGainParameters)}"); Console.WriteLine($"MagOffZero={Values(c.MagOffZero)}");
}
