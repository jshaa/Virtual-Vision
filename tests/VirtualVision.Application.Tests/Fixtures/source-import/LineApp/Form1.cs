using System;
using System.Runtime.InteropServices;

namespace LineApp
{
    public partial class Form1
    {
        private Session _session;

        [DllImport("cdio.dll")]
        private static extern int DioInit(string name, ref short id);

        [DllImport("kernel32.dll")]
        private static extern int GetTickCount();

        private void btnConnect_Click(object sender, EventArgs e)
        {
            int.TryParse(txtPort.Text.Trim(), out int port);
            int.TryParse(txtHbPort.Text.Trim(), out var hbPort);
            _session = new Session();
            _session.Connect(txtIp.Text, port, hbPort);
        }

        private void btnCamera_Click(object sender, EventArgs e)
        {
            var camera = new Camera();
            camera.Open();
        }
    }

    public class Camera
    {
        public void Open()
        {
            var format = "RGB";
            if (format == "RGB")
            {
                new Ini().Write("CAMERA", "MODE", "COLOR");
            }
        }
    }
}
