using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace TecGihan.ImsSd;

/// <summary>Converts IMS-SD format-version-2 HighEnd SD binary files to UTF-8 CSV.</summary>
public static class BinToCsvConverter
{
    public static async Task ConvertAsync(string binPath, string csvPath, bool engineeringValues = true, CancellationToken cancellationToken = default)
    {
        await using var input=File.OpenRead(binPath); using var output=new StreamWriter(File.Create(csvPath),new UTF8Encoding(false));
        var all=new byte[checked((int)input.Length)]; await input.ReadExactlyAsync(all,cancellationToken);
        if(all.Length<16) throw new ImsProtocolException("BIN file is shorter than its fixed header.");
        var version=BinaryPrimitives.ReadUInt32LittleEndian(all); if(version!=2) throw new ImsProtocolException($"BIN format {version} is not HighEnd format version 2.");
        var frequency=BitConverter.ToSingle(all,4); var matome=(int)BitConverter.ToSingle(all,8); var offset=16;
        if(frequency<=0 || matome is <1 or >1000) throw new ImsProtocolException("BIN header has invalid frequency or matome.");
        double[] Floats(int n){if(offset+n*4>all.Length)throw new ImsProtocolException("BIN calibration header is truncated.");var x=new double[n];for(var i=0;i<n;i++,offset+=4)x[i]=BitConverter.ToSingle(all,offset);return x;}
        var accZero=Floats(3); var accPrf=Floats(3); var accItf=Floats(9); offset+=4; var gyroZero=Floats(3);var gyroPrf=Floats(3);var gyroItf=Floats(9); _=Floats(11);
        var model=BinaryPrimitives.ReadUInt32LittleEndian(all.AsSpan(offset,4)); offset+=4; if(model!=1) throw new ImsProtocolException($"BIN model {model} is not HighEnd.");
        var magZero=Floats(3);var magPrf=Floats(3);_=Floats(9);var off=Floats(3);var fine=Floats(3);var sens=Floats(3);var gain=Floats(6).Select(x=>(int)x).ToArray();var offZero=Floats(3);
        var parser=new PacketParser(new Calibration(accZero,accPrf,accItf,gyroZero,gyroPrf,gyroItf,magZero,magPrf,off,fine,sens,gain,offZero),(int)frequency,matome);
        await output.WriteLineAsync("time_s,acc_x_g,acc_y_g,acc_z_g,gyro_x_deg_s,gyro_y_deg_s,gyro_z_deg_s,mag_x_uT,mag_y_uT,mag_z_uT,temperature_c,soc");
        long packet=0; var blockBytes=4+matome*18;
        while(offset+blockBytes<=all.Length){var p=new byte[12+matome*18];p.AsSpan(0,4).Fill(0xAA);all.AsSpan(offset,blockBytes).CopyTo(p.AsSpan(4));p.AsSpan(^4).Fill(0x55);foreach(var s in parser.Parse(p,packet++)){var v=engineeringValues?s:new EngineeringSample(s.TimeSeconds,0,0,0,0,0,0,0,0,0,s.Soc,s.TemperatureC);await output.WriteLineAsync(string.Join(',',new[]{v.TimeSeconds,v.AccXG,v.AccYG,v.AccZG,v.GyroXDps,v.GyroYDps,v.GyroZDps,v.MagXMicroTesla,v.MagYMicroTesla,v.MagZMicroTesla,v.TemperatureC,v.Soc}.Select(x=>Convert.ToString(x,CultureInfo.InvariantCulture))));}offset+=blockBytes;}
        if(offset!=all.Length) throw new ImsProtocolException("BIN data has a trailing partial block.");
    }
}
