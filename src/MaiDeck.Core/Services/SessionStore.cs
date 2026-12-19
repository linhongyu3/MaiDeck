using System.Text.Encodings.Web;
using System.Text.Json;

namespace MaiDeck.Services;

/// <summary>
/// Process-wide Aqua Net session. Only the access token is persisted (when the
/// user ticks "记住登录"); the password is never written to disk by MaiDeck.
/// </summary>
public sealed class SessionStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private sealed class SavedSession
    {
        public string Token { get; set; } = "";
        public string UserName { get; set; } = "";
        public string Email { get; set; } = "";
        public string? SavedAt { get; set; }
    }

    private readonly string _path;
    private readonly object _lock = new();
    private string? _token;
    private string _userName = "";
    private string _email = "";
    private bool _remember;
    private string? _savedAt;

    public SessionStore(GamePaths paths)
    {
        _path = paths.SessionPath;
        Load();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var saved = JsonSerializer.Deserialize<SavedSession>(File.ReadAllText(_path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (saved is not null && !string.IsNullOrWhiteSpace(saved.Token))
            {
                _token = saved.Token;
                _userName = saved.UserName ?? "";
                _email = saved.Email ?? "";
                _remember = true;
                _savedAt = saved.SavedAt;
            }
        }
        catch
        {
            // corrupt session file -> treat as logged out
        }
    }

    private void PersistLocked()
    {
        try
        {
            if (_remember && !string.IsNullOrEmpty(_token))
            {
                var saved = new SavedSession { Token = _token, UserName = _userName, Email = _email, SavedAt = _savedAt };
                var tmp = _path + ".tmp";
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.WriteAllText(tmp, JsonSerializer.Serialize(saved, JsonOpts));
                File.Move(tmp, _path, overwrite: true);
            }
            else
            {
                if (File.Exists(_path)) File.Delete(_path);
            }
        }
        catch
        {
            // persistence is best-effort; in-memory session still works
        }
    }

    public string? Token
    {
        get { lock (_lock) return _token; }
    }

    public bool LoggedIn
    {
        get { lock (_lock) return !string.IsNullOrEmpty(_token); }
    }

    public string UserName
    {
        get { lock (_lock) return _userName; }
    }

    public string Email
    {
        get { lock (_lock) return _email; }
    }

    public bool Remember
    {
        get { lock (_lock) return _remember; }
    }

    public string? SavedAt
    {
        get { lock (_lock) return _savedAt; }
    }

    public void Set(string token, string userName, string email, bool remember)
    {
        lock (_lock)
        {
            _token = token;
            _userName = userName ?? "";
            _email = email ?? "";
            _remember = remember;
            _savedAt = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz");
            PersistLocked();
        }
    }

    public void UpdateUserName(string userName)
    {
        if (string.IsNullOrEmpty(userName)) return;
        lock (_lock)
        {
            if (_userName == userName) return;
            _userName = userName;
            PersistLocked();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _token = null;
            _userName = "";
            _email = "";
            _remember = false;
            _savedAt = null;
            PersistLocked();
        }
    }

    public AuthStatusDto PublicAuth() => PublicAuth("https://api.my-aqua.cn", "https://web.my-aqua.net");

    public AuthStatusDto PublicAuth(string apiBase, string webBase)
    {
        lock (_lock)
        {
            return new AuthStatusDto
            {
                LoggedIn = !string.IsNullOrEmpty(_token),
                UserName = string.IsNullOrEmpty(_userName) ? null : _userName,
                Email = string.IsNullOrEmpty(_email) ? null : _email,
                Remember = _remember,
                ApiBase = apiBase,
                WebBase = webBase,
            };
        }
    }
}

public sealed class AuthStatusDto
{
    public bool LoggedIn { get; set; }
    public string? UserName { get; set; }
    public string? Email { get; set; }
    public bool Remember { get; set; }
    public string ApiBase { get; set; } = "";
    public string WebBase { get; set; } = "";
}
