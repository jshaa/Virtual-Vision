namespace LineApp
{
    partial class Form1
    {
        private System.Windows.Forms.TextBox txtIp;
        private System.Windows.Forms.TextBox txtPort;
        private System.Windows.Forms.TextBox txtHbPort;
        private System.Windows.Forms.Button btnConnect;
        private System.Windows.Forms.Button btnCamera;
        private System.Windows.Forms.TextBox txtLog;

        private void InitializeComponent()
        {
            this.txtIp = new System.Windows.Forms.TextBox();
            this.txtPort = new System.Windows.Forms.TextBox();
            this.txtHbPort = new System.Windows.Forms.TextBox();
            this.btnConnect = new System.Windows.Forms.Button();
            this.btnCamera = new System.Windows.Forms.Button();
            this.txtLog = new System.Windows.Forms.TextBox();
            this.txtIp.Name = "txtIp";
            this.txtIp.Text = "192.168.0.5";
            this.txtPort.Name = "txtPort";
            this.txtPort.Text = "7000";
            this.txtHbPort.Name = "txtHbPort";
            this.txtHbPort.Text = "7001";
            this.btnConnect.Name = "btnConnect";
            this.btnConnect.Text = "Connect";
            this.btnConnect.Click += new System.EventHandler(this.btnConnect_Click);
            this.btnCamera.Name = "btnCamera";
            this.btnCamera.Text = "카메라 연결";
            this.btnCamera.Click += new System.EventHandler(this.btnCamera_Click);
            this.txtLog.Name = "txtLog";
        }
    }
}
