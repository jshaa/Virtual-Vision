namespace PlcApp
{
    // A fixture for the source import test: PLC access through MX Component, addresses from an INI file.
    public static class Cls_Data
    {
        public static string USE;
        public static string READY;
        public static string MODEL_DATA;
        public static int LOGICAL_NUM;
    }

    public class Plc
    {
        private const int READY = 12;
        private readonly Ini _ini = new Ini();
        private ActUtlType64Lib.ActUtlType64 _act;

        public void Open()
        {
            Cls_Data.USE = _ini.READ("PLC", "USE", "");
            Cls_Data.READY = _ini.READ("PLC", "READY", "");
            Cls_Data.MODEL_DATA = _ini.READ("PLC", "MODEL_DATA", "D100");
            Cls_Data.LOGICAL_NUM = System.Convert.ToInt32(_ini.READ("PLC", "LOGICAL_NUM", "3"));
            _act = new ActUtlType64Lib.ActUtlType64();
            _act.ActLogicalStationNumber = Cls_Data.LOGICAL_NUM;
            _act.Open();
        }

        public void Monitor()
        {
            _act.GetDevice(Cls_Data.USE, out int use);
            _act.GetDevice(Cls_Data.READY, out int ready);
            _act.GetDevice(Cls_Data.MODEL_DATA, out int model);
        }

        public bool Bit_ON_OFF(string name, bool on)
        {
            switch (name)
            {
                case "READY":
                    return _act.SetDevice(Cls_Data.READY, on ? 1 : 0) == 0;
                case "USE":
                    return _act.SetDevice(Cls_Data.USE, on ? 1 : 0) == 0;
            }

            return false;
        }

        public void Force(string bit) => Bit_ON_OFF(bit, true);

        public void Loop() => Force("READY");

        public void WriteBlock(string address)
        {
            int value = READY;
            _act.WriteDeviceBlock(address, 1, ref value);
        }
    }

    public class Ini
    {
        public string READ(string section, string key, string fallback) => fallback;
    }
}
