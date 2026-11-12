namespace LineApp
{
    public class Session
    {
        private LineClient _cmd;
        private LineClient _hb;
        private LineClient _aux;
        private readonly Ini _ini = new Ini();

        public bool Connect(string ip, int port, int hbPort)
        {
            _cmd = new LineClient(ip, port, "CMD");
            _hb = new LineClient(ip, hbPort, "HB");
            _aux = new LineClient(ip, System.Convert.ToInt32(_ini.Read("NET", "AUX_PORT", "7100")), "AUX");
            _cmd.Send(Protocol.Hello + "\r\n");
            _hb.Send(Protocol.Ping + "\r\n");
            return WaitFor(Protocol.HelloOk) && WaitFor(Protocol.Pong);
        }

        public void OnLine(string line)
        {
            switch (line)
            {
                case Protocol.Start:
                    _cmd.Send(Protocol.Done + "\r\n");
                    break;
            }
        }

        private bool WaitFor(string expected) => true;
    }

    public class Ini
    {
        public string Read(string section, string key, string fallback) => fallback;

        public void Write(string section, string key, string value)
        {
        }
    }
}
