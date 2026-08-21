using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;

namespace TecGihan.ImsSd;

/// <summary>High-level recording operations. Invoking these methods operates a connected device.</summary>
public sealed class ImsRecorder(ImsDevice device)
{
    private readonly ImsDevice _device = device;

    /// <summary>Starts a PC recording immediately through EXT then TRIG and writes engineering values to UTF-8 CSV.</summary>
    public Task RecordPcAsync(string csvPath, TimeSpan duration, CancellationToken cancellationToken = default) => RecordPcCoreAsync(csvPath, duration, false, cancellationToken);

    /// <summary>Records to the PC while temporarily disabling SD saving, then restores the original setting.</summary>
    public Task RecordPcWithoutSdSavingAsync(string csvPath, TimeSpan duration, CancellationToken cancellationToken = default) => RecordWithSdSavingDisabledAsync(() => RecordPcCoreAsync(csvPath,duration,false,cancellationToken),cancellationToken);

    /// <summary>Arms an external trigger PC recording while temporarily disabling SD saving, then restores the original setting.</summary>
    public Task RecordPcWithExternalTriggerWithoutSdSavingAsync(string csvPath, TimeSpan duration, TimeSpan triggerTimeout, CancellationToken cancellationToken = default) => RecordWithSdSavingDisabledAsync(() => RecordPcCoreAsync(csvPath,duration,true,cancellationToken,triggerTimeout),cancellationToken);

    private async Task RecordWithSdSavingDisabledAsync(Func<Task> recording, CancellationToken cancellationToken)
    {
        await _device.GetStatusAsync(cancellationToken);
        var settings=await _device.GetSettingsAsync(cancellationToken);
        if(_device.Status!=DeviceStatus.Idle) throw new ImsProtocolException($"'{_device.Status}' is not IDLE; PC recording cannot be armed.");
        await _device.RefreshCalibrationAsync(cancellationToken);
        if(!settings.SaveToFlash) { await recording(); return; }

        Exception? recordingFailure=null;
        try
        {
            await _device.SetSaveToFlashAsync(false,cancellationToken);
            await recording();
        }
        catch(Exception ex) { recordingFailure=ex; throw; }
        finally
        {
            try
            {
                await _device.SetSaveToFlashAsync(true,CancellationToken.None);
                var restored=await _device.GetSettingsAsync(CancellationToken.None);
                if(!restored.SaveToFlash) throw new ImsProtocolException("SaveToFlash was not restored after PC recording.");
            }
            catch(Exception restoreFailure) when(recordingFailure is not null) { throw new AggregateException("PC recording failed and SaveToFlash restoration also failed.",recordingFailure,restoreFailure); }
        }
    }

    /// <summary>Arms EXT and writes data after an external trigger is detected. The timeout limits the armed state.</summary>
    public Task RecordPcWithExternalTriggerAsync(string csvPath, TimeSpan duration, TimeSpan triggerTimeout, CancellationToken cancellationToken = default) => RecordPcCoreAsync(csvPath, duration, true, cancellationToken, triggerTimeout);

    /// <summary>Starts SD recording through EXT then TRIG and waits for the device to return to IDLE.</summary>
    public async Task RecordSdAsync(TimeSpan maximumDuration, CancellationToken cancellationToken = default)
    {
        ValidateDuration(maximumDuration); await _device.EnterExternalTriggerAsync(cancellationToken); await _device.SendTriggerAsync(cancellationToken);
        await WaitForSdCompletionAsync(maximumDuration, cancellationToken);
    }

    /// <summary>Records to SD using the requested file settings, then restores the original persistent settings.</summary>
    public Task RecordSdWithTemporarySettingsAsync(string header, int stepNumber, int saveTimeSeconds, TimeSpan completionTimeout, CancellationToken cancellationToken = default) => RecordSdWithSettingsCoreAsync(header,stepNumber,saveTimeSeconds,() => RecordSdAsync(completionTimeout,cancellationToken),cancellationToken);

    /// <summary>Arms an external-trigger SD recording using temporary file settings, then restores the original persistent settings.</summary>
    public Task RecordSdWithExternalTriggerTemporarySettingsAsync(string header, int stepNumber, int saveTimeSeconds, TimeSpan triggerTimeout, TimeSpan completionTimeout, CancellationToken cancellationToken = default) => RecordSdWithSettingsCoreAsync(header,stepNumber,saveTimeSeconds,() => RecordSdWithExternalTriggerAsync(triggerTimeout,completionTimeout,cancellationToken),cancellationToken);

    private async Task RecordSdWithSettingsCoreAsync(string header, int stepNumber, int saveTimeSeconds, Func<Task> recording, CancellationToken cancellationToken)
    {
        await _device.GetStatusAsync(cancellationToken);
        if(_device.Status!=DeviceStatus.Idle) throw new ImsProtocolException($"'{_device.Status}' is not IDLE; SD recording cannot be armed.");
        var original=await _device.GetSettingsAsync(cancellationToken); Exception? recordingFailure=null;
        try
        {
            if(!original.SaveToFlash) await _device.SetSaveToFlashAsync(true,cancellationToken);
            if(original.Header!=header) await _device.SetHeaderAsync(header,cancellationToken);
            if(original.StepNumber!=stepNumber) await _device.SetStepNumberAsync(stepNumber,cancellationToken);
            if(original.SaveTimeSeconds!=saveTimeSeconds) await _device.SetSaveTimeAsync(saveTimeSeconds,cancellationToken);
            await recording();
        }
        catch(Exception ex) { recordingFailure=ex; }

        var restoreFailures=new List<Exception>();
        async Task Restore(Func<Task> action) { try { await action(); } catch(Exception ex) { restoreFailures.Add(ex); } }
        await Restore(() => original.SaveTimeSeconds==saveTimeSeconds ? Task.CompletedTask : _device.SetSaveTimeAsync(original.SaveTimeSeconds,CancellationToken.None));
        await Restore(() => original.StepNumber==stepNumber ? Task.CompletedTask : _device.SetStepNumberAsync(original.StepNumber,CancellationToken.None));
        await Restore(() => original.Header==header ? Task.CompletedTask : _device.SetHeaderAsync(original.Header,CancellationToken.None));
        await Restore(() => original.SaveToFlash ? Task.CompletedTask : _device.SetSaveToFlashAsync(false,CancellationToken.None));
        var restored=await _device.GetSettingsAsync(CancellationToken.None);
        if(restored.SaveToFlash!=original.SaveToFlash || restored.Header!=original.Header || restored.StepNumber!=original.StepNumber || restored.SaveTimeSeconds!=original.SaveTimeSeconds) restoreFailures.Add(new ImsProtocolException("SD recording settings were not restored."));
        if(recordingFailure is not null && restoreFailures.Count>0) throw new AggregateException("SD recording failed and settings restoration also failed.",[recordingFailure,..restoreFailures]);
        if(recordingFailure is not null) ExceptionDispatchInfo.Capture(recordingFailure).Throw();
        if(restoreFailures.Count>0) throw new AggregateException("SD recording completed but settings restoration failed.",restoreFailures);
    }

    /// <summary>Arms an SD recording and waits for an external trigger, bounded by triggerTimeout.</summary>
    public async Task RecordSdWithExternalTriggerAsync(TimeSpan triggerTimeout, TimeSpan maximumDuration, CancellationToken cancellationToken = default)
    {
        ValidateDuration(maximumDuration); ValidateDuration(triggerTimeout); await _device.EnterExternalTriggerAsync(cancellationToken);
        var started=Stopwatch.StartNew();
        try
        {
            while(started.Elapsed<triggerTimeout) { await Task.Delay(TimeSpan.FromMilliseconds(200),cancellationToken); await _device.RefreshAsync(cancellationToken); if(_device.Status==DeviceStatus.Measure) { await WaitForSdCompletionAsync(maximumDuration,cancellationToken); return; } }
            throw new TimeoutException($"External trigger was not detected within {triggerTimeout.TotalSeconds:F1}s.");
        }
        finally { await StopIfActiveAsync(); }
    }

    private async Task RecordPcCoreAsync(string csvPath, TimeSpan duration, bool externalTrigger, CancellationToken ct, TimeSpan? triggerTimeout = null)
    {
        ValidateDuration(duration); if(string.IsNullOrWhiteSpace(csvPath)) throw new ArgumentException("CSV path is required.",nameof(csvPath));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(csvPath))!);
        await _device.EnterExternalTriggerAsync(ct);
        var triggered=!externalTrigger;
        try
        {
            if(!externalTrigger) await _device.SendTriggerAsync(ct);
            await using var stream=File.Create(csvPath); await using var writer=new StreamWriter(stream,new UTF8Encoding(false));
            await writer.WriteLineAsync("time_s,acc_x_g,acc_y_g,acc_z_g,gyro_x_deg_s,gyro_y_deg_s,gyro_z_deg_s,mag_x_uT,mag_y_uT,mag_z_uT,soc,temperature_c");
            var started=Stopwatch.StartNew();
            // Keep a small reception grace period after the requested duration so a low-rate stream can deliver
            // the next packet that makes the elapsed-duration check exit normally.
            var timeoutDuration=(externalTrigger ? triggerTimeout!.Value+duration : duration)+TimeSpan.FromSeconds(2);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(timeoutDuration);
            var packetTimeout=externalTrigger ? triggerTimeout!.Value+TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(2);
            await foreach(var s in _device.ReadRealtimeAsync(packetTimeout,timeout.Token))
            {
                if(!triggered) { triggered=true; started.Restart(); }
                if(started.Elapsed>duration) break;
                await writer.WriteLineAsync(ToCsv(s));
            }
            if(!triggered) throw new TimeoutException($"External trigger was not detected within {triggerTimeout!.Value.TotalSeconds:F1}s.");
        }
        catch(TimeoutException ex) when(externalTrigger && !triggered) { throw new TimeoutException($"External trigger was not detected within {triggerTimeout!.Value.TotalSeconds:F1}s.",ex); }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested && externalTrigger && !triggered) { throw new TimeoutException($"External trigger was not detected within {triggerTimeout!.Value.TotalSeconds:F1}s."); }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested) { throw new TimeoutException("PC recording timed out before the requested recording completed."); }
        finally { await StopIfActiveAsync(); }
    }

    private async Task WaitForSdCompletionAsync(TimeSpan maximumDuration, CancellationToken ct)
    {
        var clock=Stopwatch.StartNew();
        try { while(clock.Elapsed<maximumDuration) { await Task.Delay(TimeSpan.FromMilliseconds(500),ct); await _device.RefreshAsync(ct); if(_device.Status==DeviceStatus.Idle) return; } throw new TimeoutException($"SD recording did not complete within {maximumDuration.TotalSeconds:F1}s."); }
        finally { await StopIfActiveAsync(); }
    }
    private async Task StopIfActiveAsync() { if(_device.IsConnected && _device.Status is DeviceStatus.Measure or DeviceStatus.ExternalTrigger) await _device.StopMeasurementAsync(); }
    private static void ValidateDuration(TimeSpan value) { if(value<=TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(value)); }
    private static string ToCsv(EngineeringSample s) => string.Join(',',new object[]{s.TimeSeconds,s.AccXG,s.AccYG,s.AccZG,s.GyroXDps,s.GyroYDps,s.GyroZDps,s.MagXMicroTesla,s.MagYMicroTesla,s.MagZMicroTesla,s.Soc,s.TemperatureC}.Select(x=>Convert.ToString(x,CultureInfo.InvariantCulture)));
}
