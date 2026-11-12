using System.IO;
using System.Net.Sockets;
using System.Text;

namespace LineApp
{
    public class LineClient
    {
        private readonly string _host;
        private readonly int _port;
        private TcpClient _client;
        private StreamReader _reader;

        public LineClient(string host, int port, string tag)
        {
            _host = host;
            _port = port;
        }

        public void Run()
        {
            _client = new TcpClient();
            _client.Connect(_host, _port);
            _reader = new StreamReader(_client.GetStream(), Encoding.UTF8);
            var line = _reader.ReadLine();
        }

        public void Send(string message)
        {
            var bytes = Encoding.UTF8.GetBytes(message);
            _client.GetStream().Write(bytes, 0, bytes.Length);
        }
    }
}
