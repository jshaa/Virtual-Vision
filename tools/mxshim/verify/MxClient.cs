// A stand-in for a customer program: written exactly as MX Component's own samples are, against the product's interop
// assemblies, with no knowledge of VirtualVision. verify.ps1 compiles it and runs it with the shim in place.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Forms;

internal static class MxClient
{
    private static int _failures;

    private static void Check(string what, bool ok, string detail)
    {
        Console.WriteLine((ok ? "OK   " : "FAIL ") + what + "  " + detail);
        if (!ok)
        {
            _failures++;
        }
    }

    [STAThread]
    private static int Main()
    {
        Code();
        Form();
        Console.WriteLine(_failures == 0 ? "ALL PASSED" : _failures + " FAILED");
        return _failures == 0 ? 0 : 1;
    }

    // "Creating an object" style: new ActUtlTypeClass(), as in the product's Act_2019 sample.
    private static void Code()
    {
        var mx = new ActUtlTypeLib.ActUtlTypeClass();
        var events = new List<string>();
        mx.OnDeviceStatus += (device, data, code) => events.Add(device + "=" + data);

        mx.ActLogicalStationNumber = 1;
        int rc = mx.Open();
        Check("Open", rc == 0, rc.ToString("X8"));

        int value;
        rc = mx.GetDevice("D100", out value);
        Check("GetDevice D100 (-5 as LONG)", rc == 0 && value == 65531, value.ToString());

        short shortValue;
        rc = mx.GetDevice2("D100", out shortValue);
        Check("GetDevice2 D100", rc == 0 && shortValue == -5, shortValue.ToString());

        rc = mx.SetDevice("D300", 777);
        rc |= mx.GetDevice("D300", out value);
        Check("SetDevice/GetDevice D300", rc == 0 && value == 777, value.ToString());

        // The sample passes the first element by reference; the control fills the whole array.
        var block = new int[2];
        rc = mx.ReadDeviceBlock("D200", 2, out block[0]);
        Check("ReadDeviceBlock D200", rc == 0 && block[0] == 0x1170 && block[1] == 1, block[0] + "," + block[1]);

        var write = new int[] { 11, 22, 33 };
        rc = mx.WriteDeviceRandom("D400\nD401\nM7", 3, ref write[0]);
        var read = new int[3];
        rc |= mx.ReadDeviceRandom("D400\nD401\nM7", 3, out read[0]);
        Check("Write/ReadDeviceRandom", rc == 0 && read[0] == 11 && read[1] == 22 && read[2] == 1, string.Join(",", read));

        string cpu;
        int cpuCode;
        rc = mx.GetCpuType(out cpu, out cpuCode);
        Check("GetCpuType (CPU_R08CPU = 0x1002)", rc == 0 && cpu == "R08CPU" && cpuCode == 0x1002, cpu + " 0x" + cpuCode.ToString("X"));

        var watch = new int[] { 1 };
        rc = mx.EntryDeviceStatus("M200", 1, 1, ref watch[0]);
        Check("EntryDeviceStatus", rc == 0, rc.ToString("X8"));
        mx.SetDevice("M200", 1);
        var until = DateTime.UtcNow.AddSeconds(4);
        while (events.Count == 0 && DateTime.UtcNow < until)
        {
            Application.DoEvents();
            Thread.Sleep(20);
        }

        Check("OnDeviceStatus on the UI thread", events.Count == 1 && events[0] == "M200=1", string.Join(";", events));
        mx.FreeDeviceStatus();

        rc = mx.Close();
        Check("Close", rc == 0, rc.ToString("X8"));
    }

    // "Pasting a control on a form" style, through the AxHost wrapper Visual Studio generates.
    private static void Form()
    {
        using (var form = new Form())
        {
            var control = new AxActUtlTypeLib.AxActUtlType();
            ((System.ComponentModel.ISupportInitialize)control).BeginInit();
            form.Controls.Add(control);
            ((System.ComponentModel.ISupportInitialize)control).EndInit();
            form.Show();
            Application.DoEvents();

            control.ActLogicalStationNumber = 1;
            int rc = control.Open();
            Check("Form control Open", rc == 0, rc.ToString("X8"));
            int value;
            rc = control.GetDevice("D300", out value);
            Check("Form control GetDevice", rc == 0 && value == 777, value.ToString());
            control.Close();
            form.Close();
        }
    }
}
