namespace QScopeWinFormsDemo;

public partial class Form1 : Form
{
    public Form1()
    {
        InitializeComponent();
        Text = "QScope WinForms Demo";
        var title = new Label
        {
            Name = "LblTitle",
            Text = "QScope · WinForms Demo",
            Font = new Font("Segoe UI", 14, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(24, 20),
        };
        var card = new Panel
        {
            Name = "PanelCard",
            BackColor = Color.White,
            Size = new Size(420, 120),
            Location = new Point(24, 60),
        };
        var info = new Label
        {
            Name = "LblInfo",
            Text = "QScope 注入探测：枚举 Control 树，改 Text/BackColor 可保存回写。",
            AutoSize = true,
            Location = new Point(12, 12),
        };
        var btn = new Button
        {
            Name = "BtnClick",
            Text = "点我",
            Location = new Point(24, 200),
            Size = new Size(120, 34),
        };
        card.Controls.Add(info);
        Controls.Add(title);
        Controls.Add(card);
        Controls.Add(btn);
        BackColor = Color.FromArgb(246, 247, 251);
    }
}
