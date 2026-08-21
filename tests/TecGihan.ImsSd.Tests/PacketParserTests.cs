using System.Buffers.Binary;
using System;
using TecGihan.ImsSd;
using Xunit;

namespace TecGihan.ImsSd.Tests;

public sealed class PacketParserTests
{
    [Fact]
    public void ParsesLittleEndianAxisOrderAndSigns()
    {
        var p=new PacketParser(Calibration.Identity, 100, 1); var data=new byte[p.PacketSize]; data.AsSpan(0,4).Fill(0xAA); data.AsSpan(^4).Fill(0x55);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(4), 0); BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6), 80);
        // Wire order: Z, X, Y. Y and Z are inverted by the public API.
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(8), 30); BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(10), 10); BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(12), 20);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(14), 60); BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(16), 40); BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(18), 50);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(20), 90); BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(22), 70); BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(24), 80);
        var v=Assert.Single(p.Parse(data,0)); Assert.Equal(10,v.AccXG);Assert.Equal(-20,v.AccYG);Assert.Equal(-30,v.AccZG);Assert.Equal(40,v.GyroXDps);Assert.Equal(-50,v.GyroYDps);Assert.Equal(-60,v.GyroZDps);Assert.Equal(80,v.Soc);
    }
    [Fact]
    public void RejectsInvalidPacketFooter()
    {
        var p=new PacketParser(Calibration.Identity,100,1); var data=new byte[p.PacketSize]; data.AsSpan(0,4).Fill(0xAA); Assert.Throws<ImsProtocolException>(()=>p.Parse(data,0));
    }

    [Fact]
    public void AppliesAmi306CrossAxisGainCompensation()
    {
        var calibration=Calibration.Identity with { MagSensitivity=[100,100,100], MagGainParameters=[127,127,227,127,127,127] };
        var p=new PacketParser(calibration,100,1); var data=new byte[p.PacketSize]; data.AsSpan(0,4).Fill(0xAA);data.AsSpan(^4).Fill(0x55);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(22),100); // Mag X
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(24),100); // Mag Y
        var v=Assert.Single(p.Parse(data,0));
        Assert.Equal(90,v.MagXMicroTesla,6); // YX cross-axis correction subtracts 10 µT
        Assert.Equal(100,v.MagYMicroTesla,6);
    }
}
