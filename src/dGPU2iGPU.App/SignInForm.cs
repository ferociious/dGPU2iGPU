namespace dGPU2iGPU.App;

/// <summary>
/// Email and password dialog for optional sign-in. The form only collects
/// input; the caller performs the network sign-in and shows any error here.
/// The free tier never requires this dialog.
/// </summary>
public sealed class SignInForm : Form
{
    private readonly TextBox _email = new();
    private readonly TextBox _password = new();
    private readonly Label _error = new();

    public SignInForm(string? initialEmail = null, bool defaultRegister = false)
    {
        Text = defaultRegister ? "dGPU2iGPU create account" : "dGPU2iGPU sign-in";
        ClientSize = new Size(380, 230);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;

        var emailLabel = new Label { Text = "Email", Location = new Point(16, 14), AutoSize = true };
        _email.Location = new Point(16, 36);
        _email.Size = new Size(348, 27);
        _email.PlaceholderText = "you@example.com";
        if (!string.IsNullOrWhiteSpace(initialEmail))
        {
            _email.Text = initialEmail;
        }

        var passwordLabel = new Label { Text = "Password", Location = new Point(16, 74), AutoSize = true };
        _password.Location = new Point(16, 96);
        _password.Size = new Size(348, 27);
        _password.UseSystemPasswordChar = true;

        _error.Location = new Point(16, 132);
        _error.Size = new Size(348, 36);
        _error.ForeColor = Color.Firebrick;
        _error.AutoSize = false;

        var signIn = new Button
        {
            Text = "Sign in",
            Location = new Point(196, 180),
            Size = new Size(80, 32),
            DialogResult = DialogResult.OK,
        };
        signIn.Click += (_, _) => RegisterMode = false;

        var createAccount = new Button
        {
            Text = "Create account",
            Location = new Point(92, 180),
            Size = new Size(100, 32),
            DialogResult = DialogResult.OK,
        };
        createAccount.Click += (_, _) => RegisterMode = true;

        var cancel = new Button
        {
            Text = "Cancel",
            Location = new Point(284, 180),
            Size = new Size(80, 32),
            DialogResult = DialogResult.Cancel,
        };

        Controls.AddRange([emailLabel, _email, passwordLabel, _password, _error, createAccount, signIn, cancel]);
        RegisterMode = defaultRegister;
        AcceptButton = defaultRegister ? createAccount : signIn;
        CancelButton = cancel;
    }

    public string Email => _email.Text.Trim();

    public string Password => _password.Text;

    /// <summary>True when the user chose Create account instead of Sign in.</summary>
    public bool RegisterMode { get; private set; }

    public void ShowError(string message) => _error.Text = message;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _email.Focus();
    }
}
