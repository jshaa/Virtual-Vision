using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace PlcApp
{
    // A fixture for the source import test: a raw socket server exchanging fixed-size binary records.
    public class ServerModule
    {
        private readonly Socket _socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        private int Port_number;

        public ServerModule()
        {
            Port_number = 6000;
        }

        public void Start()
        {
            _socket.Bind(new IPEndPoint(IPAddress.Any, Port_number));
            _socket.Listen(1);
            var size = Marshal.SizeOf(typeof(Packet));
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public class Packet
    {
        public int s_index = -1;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] s_name = new byte[16];
        public short m_result_code;
    }
}
