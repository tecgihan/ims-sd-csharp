using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using TecGihan.ImsSd;
using Xunit;

namespace TecGihan.ImsSd.Tests;

public sealed class ImsDeviceTests
{
    [Fact]
    public async Task ConnectAndSetFrequencyAreSerializedAndRequireIdle()
    {
        var transport=new ScriptedTransport("SERIAL_123\n","VERSION_Ver.2.2.0\n","STATUS_IDLE\n","FREQUENCY_100\n","MATOME_10\n","ACC_RANGE_4\n","TYPE_IMS-SD\n","MS_SD_MODEL_1\n","STATUS_IDLE\n","SET_FREQUENCY_OK\n");
        await using var device=new ImsDevice(transport); await device.ConnectAsync("COM9"); await device.SetFrequencyAsync(200);
        Assert.Equal(200,device.FrequencyHz); Assert.Equal(new[]{"GET_SERIAL","GET_VERSION","GET_STATUS","GET_FREQUENCY","GET_MATOME","GET_ACC_RANGE","GET_TYPE","GET_MS_SD_MODEL","GET_STATUS","SET_FREQUENCY_200"},transport.Commands);
    }

    [Fact]
    public async Task SetMatomePcRejectsValuesUnsupportedByFirmwareBeforeSerialWrite()
    {
        await using var device=new ImsDevice(new ScriptedTransport());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(()=>device.SetMatomePcAsync(3));
    }
    [Fact]
    public async Task UnexpectedSdFailureIsNotSilentlyIgnored()
    {
        var transport=new ScriptedTransport("SET_FILE_REMOVE_NG\n"); await using var device=new ImsDevice(transport);
        await Assert.ThrowsAsync<ImsProtocolException>(()=>device.DeleteFileAsync("x.BIN"));
    }

    [Fact]
    public async Task SdFileListUsesTheFirmwareOneBasedIndex()
    {
        var transport=new ScriptedTransport("FILE_COUNT_1\n","FILE_INFO_A.BIN,10,2026,8,20,12,30,5\n"); await using var device=new ImsDevice(transport);
        var file=Assert.Single(await device.ListFilesAsync());
        Assert.Equal("A.BIN",file.FileName); Assert.Equal(new[]{"GET_FILE_COUNT","GET_FILE_INFO_1"},transport.Commands);
    }

    [Fact]
    public async Task StopSkipsMixedBinaryPacketsBeforeAcknowledgement()
    {
        var transport=new ScriptedTransport("\xAA\xAA\xAA\xAA\x01\x02\x03\x04STOP_OK\nSTATUS_IDLE\n"); await using var device=new ImsDevice(transport);
        await device.StopMeasurementAsync();
        Assert.Equal(DeviceStatus.Idle,device.Status); Assert.Equal(new[]{"STOP","GET_STATUS"},transport.Commands);
    }

    [Fact]
    public async Task StopHandlesAcknowledgementAtReceiveBufferBoundaryAndSplitStatusResponse()
    {
        var response=Enumerable.Repeat((byte)0xAA,240).Concat(Encoding.ASCII.GetBytes("STOP_OK\nSTATUS_IDLE\n"));
        var transport=new ScriptedTransport(response); await using var device=new ImsDevice(transport);
        await device.StopMeasurementAsync();
        Assert.Equal(DeviceStatus.Idle,device.Status); Assert.Equal(new[]{"STOP","GET_STATUS"},transport.Commands);
    }

    [Fact]
    public async Task SdDownloadAcceptsActualLoadStopResponseAndConfirmsIdle()
    {
        var transport=new ScriptedTransport("STATUS_IDLE\n","SET_START_LOAD_OK\n",new string('\0',8194),"LOAD_STOP_OK\n","STATUS_IDLE\n"); await using var device=new ImsDevice(transport); await using var output=new MemoryStream();
        await device.DownloadFileAsync("A.BIN",output);
        Assert.Empty(output.ToArray()); Assert.Equal(DeviceStatus.Idle,device.Status); Assert.Equal(new[]{"GET_STATUS","SET_START_LOAD_A.BIN","LOAD_DATA","LOAD_STOP","GET_STATUS"},transport.Commands);
    }

    [Fact]
    public async Task SdDownloadFailureBlockIsReportedAfterLoadStopAndIdleConfirmation()
    {
        var failedBlock=new byte[8194]; failedBlock[0]=byte.MaxValue; failedBlock[1]=byte.MaxValue;
        var responses=Encoding.ASCII.GetBytes("STATUS_IDLE\nSET_START_LOAD_OK\n").Concat(failedBlock).Concat(Encoding.ASCII.GetBytes("LOAD_STOP_OK\nSTATUS_IDLE\n"));
        var transport=new ScriptedTransport(responses); await using var device=new ImsDevice(transport); await using var output=new MemoryStream();
        var exception=await Assert.ThrowsAsync<ImsProtocolException>(()=>device.DownloadFileAsync("A.BIN",output));
        Assert.Contains("SD download failed",exception.Message); Assert.Empty(output.ToArray()); Assert.Equal(DeviceStatus.Idle,device.Status);
        Assert.Equal(new[]{"GET_STATUS","SET_START_LOAD_A.BIN","LOAD_DATA","LOAD_STOP","GET_STATUS"},transport.Commands);
    }

    [Fact]
    public async Task RealtimeReadHandlesSplitAndConcatenatedPackets()
    {
        static byte[] Packet()
        {
            var packet=new byte[192]; packet.AsSpan(0,4).Fill(0xAA); packet.AsSpan(^4).Fill(0x55); packet[6]=80;
            return packet;
        }

        var transport=new ScriptedTransport(Packet().Concat(Packet()),3); await using var device=new ImsDevice(transport);
        using var cancellation=new CancellationTokenSource(); await using var samples=device.ReadRealtimeAsync(TimeSpan.FromSeconds(1),cancellation.Token).GetAsyncEnumerator();
        Assert.True(await samples.MoveNextAsync()); Assert.Equal(0,samples.Current.TimeSeconds);
        for(var index=1;index<10;index++) Assert.True(await samples.MoveNextAsync());
        Assert.True(await samples.MoveNextAsync()); Assert.Equal(0.1,samples.Current.TimeSeconds,12);
        cancellation.Cancel();
    }

    [Fact]
    public async Task ClosedSerialConnectionIsReportedInsteadOfBeingIgnored()
    {
        var transport=new ScriptedTransport(); await using var device=new ImsDevice(transport);
        var exception=await Assert.ThrowsAsync<ImsProtocolException>(()=>device.GetStatusAsync());
        Assert.Contains("serial connection closed",exception.Message); Assert.Equal(new[]{"GET_STATUS"},transport.Commands);
    }

    [Fact]
    public async Task MissingCommandResponseTimesOutWithCommandContext()
    {
        var transport=new CommandResponseTransport(new Dictionary<string,Queue<string>>()); await using var device=new ImsDevice(transport);
        var exception=await Assert.ThrowsAsync<TimeoutException>(()=>device.GetStatusAsync());
        Assert.Contains("GET_STATUS",exception.Message); Assert.Contains("timed out",exception.Message); Assert.Equal(new[]{"GET_STATUS"},transport.Commands);
    }

    [Fact]
    public async Task StopWriteFailureIsReportedInsteadOfBeingIgnored()
    {
        await using var device=new ImsDevice(new WriteFailTransport());
        var exception=await Assert.ThrowsAsync<IOException>(()=>device.StopMeasurementAsync());
        Assert.Contains("write failed",exception.Message);
    }

    [Fact]
    public async Task ExternalTriggerTimeoutStopsDeviceWithoutLeavingReadOperation()
    {
        var transport=new CommandResponseTransport(new Dictionary<string,Queue<string>>
        {
            ["GET_STATUS"]=new(["STATUS_IDLE\n","STATUS_IDLE\n"]), ["EXT"]=new(["EXT_OK\n"]), ["STOP"]=new(["STOP_OK\n"])
        });
        var path=Path.Combine(Path.GetTempPath(),$"ims-sd-{Guid.NewGuid():N}.csv");
        try
        {
            await using var device=new ImsDevice(transport); var recorder=new ImsRecorder(device);
            var exception=await Assert.ThrowsAsync<TimeoutException>(() => recorder.RecordPcWithExternalTriggerAsync(path,TimeSpan.FromMilliseconds(1),TimeSpan.FromMilliseconds(1)));
            Assert.StartsWith("External trigger was not detected",exception.Message);
            Assert.Equal(DeviceStatus.Idle,device.Status); Assert.Equal(new[]{"GET_STATUS","EXT","STOP","GET_STATUS"},transport.Commands);
        }
        finally { if(File.Exists(path)) File.Delete(path); }
    }

    private sealed class ScriptedTransport : ISerialTransport
    {
        private readonly Queue<byte> _incoming;
        private readonly int _maximumReadBytes;
        public List<string> Commands { get; }=[];
        public bool IsOpen { get; private set; }
        public ScriptedTransport(params string[] responses) : this(responses.SelectMany(Encoding.ASCII.GetBytes)) { }
        public ScriptedTransport(IEnumerable<byte> responses, int maximumReadBytes = int.MaxValue) { _incoming=new(responses); _maximumReadBytes=maximumReadBytes; }
        public ValueTask OpenAsync(string name,CancellationToken ct){IsOpen=true;return ValueTask.CompletedTask;}
        public ValueTask CloseAsync(){IsOpen=false;return ValueTask.CompletedTask;}
        public ValueTask WriteAsync(ReadOnlyMemory<byte> data,CancellationToken ct){Commands.Add(Encoding.ASCII.GetString(data.Span).Trim());return ValueTask.CompletedTask;}
        public ValueTask<int> ReadAsync(Memory<byte> destination,CancellationToken ct){if(_incoming.Count==0)return ValueTask.FromResult(0);var n=Math.Min(Math.Min(destination.Length,_incoming.Count),_maximumReadBytes);for(var i=0;i<n;i++)destination.Span[i]=_incoming.Dequeue();return ValueTask.FromResult(n);}
        public ValueTask DiscardBuffersAsync(CancellationToken ct)=>ValueTask.CompletedTask;
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
    }

    private sealed class CommandResponseTransport(Dictionary<string,Queue<string>> responses) : ISerialTransport
    {
        private readonly Dictionary<string,Queue<string>> _responses=responses;
        private Queue<byte>? _incoming;
        public List<string> Commands { get; }=[];
        public bool IsOpen => true;
        public ValueTask OpenAsync(string name,CancellationToken ct)=>ValueTask.CompletedTask;
        public ValueTask CloseAsync()=>ValueTask.CompletedTask;
        public ValueTask WriteAsync(ReadOnlyMemory<byte> data,CancellationToken ct)
        {
            var command=Encoding.ASCII.GetString(data.Span).Trim(); Commands.Add(command);
            if(_responses.TryGetValue(command,out var queued) && queued.TryDequeue(out var response)) _incoming=new Queue<byte>(Encoding.ASCII.GetBytes(response));
            return ValueTask.CompletedTask;
        }
        public async ValueTask<int> ReadAsync(Memory<byte> destination,CancellationToken ct)
        {
            if(_incoming is { Count: > 0 }) { var count=Math.Min(destination.Length,_incoming.Count); for(var i=0;i<count;i++) destination.Span[i]=_incoming.Dequeue(); return count; }
            await Task.Delay(TimeSpan.FromMilliseconds(10),ct); throw new TimeoutException("No data available.");
        }
        public ValueTask DiscardBuffersAsync(CancellationToken ct)=>ValueTask.CompletedTask;
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
    }

    private sealed class WriteFailTransport : ISerialTransport
    {
        public bool IsOpen => true;
        public ValueTask OpenAsync(string name,CancellationToken ct)=>ValueTask.CompletedTask;
        public ValueTask CloseAsync()=>ValueTask.CompletedTask;
        public ValueTask WriteAsync(ReadOnlyMemory<byte> data,CancellationToken ct)=>ValueTask.FromException(new IOException("STOP write failed."));
        public ValueTask<int> ReadAsync(Memory<byte> destination,CancellationToken ct)=>ValueTask.FromResult(0);
        public ValueTask DiscardBuffersAsync(CancellationToken ct)=>ValueTask.CompletedTask;
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
    }
}
