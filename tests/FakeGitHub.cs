// A stand-in for GitHub's API on 127.0.0.1, for C# update tests: serves /releases/latest,
// /releases?per_page=100, and asset downloads, answering 404 without the token when RequireToken
// is set (like a private repository) or when Published is false (no release yet).
// Copy unchanged into <app>\tests\FakeGitHub.cs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

sealed class FakeGitHub : IDisposable
{
    readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
    readonly Thread thread;
    volatile bool stopping;
    public readonly List<string> Requests = new List<string>();   // "/path auth=yes|no"
    public string Token = "testtoken";
    public bool RequireToken = true;
    public bool Published = true;
    public string Tag = "v9.9";
    public string Notes = "- Faster\n- Better";
    public readonly List<KeyValuePair<string, string>> OlderReleases = new List<KeyValuePair<string, string>>();
    public readonly Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>();   // asset name -> bytes

    public FakeGitHub()
    {
        listener.Start();
        thread = new Thread(Serve);
        thread.IsBackground = true;
        thread.Start();
    }

    public string Base { get { return "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port; } }

    void Serve()
    {
        while (!stopping)
        {
            TcpClient c;
            try { c = listener.AcceptTcpClient(); }
            catch (Exception) { return; }
            try { Handle(c); } catch (Exception) { }
            finally { c.Close(); }
        }
    }

    void Handle(TcpClient c)
    {
        NetworkStream s = c.GetStream();
        StreamReader r = new StreamReader(s, Encoding.ASCII);
        string first = r.ReadLine() ?? "";
        bool auth = false;
        string line;
        while (!string.IsNullOrEmpty(line = r.ReadLine()))
            if (line.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase) && line.EndsWith("Bearer " + Token)) auth = true;
        string[] parts = first.Split(' ');
        string path = parts.Length > 1 ? parts[1] : "/";
        lock (Requests) Requests.Add(path + " auth=" + (auth ? "yes" : "no"));
        if ((RequireToken && !auth) || !Published)
        {
            Send(s, 404, "application/json", Encoding.UTF8.GetBytes("{\"message\":\"Not Found\"}"));
            return;
        }
        if (path.EndsWith("/releases/latest"))
        {
            Send(s, 200, "application/json", Encoding.UTF8.GetBytes(ReleaseJson(Tag, Notes, true)));
            return;
        }
        if (path.Contains("/releases?per_page="))
        {
            StringBuilder list = new StringBuilder("[");
            list.Append(ReleaseJson(Tag, Notes, true));
            foreach (KeyValuePair<string, string> old in OlderReleases)
                list.Append(',').Append(ReleaseJson(old.Key, old.Value, false));
            list.Append(']');
            Send(s, 200, "application/json", Encoding.UTF8.GetBytes(list.ToString()));
            return;
        }
        foreach (KeyValuePair<string, byte[]> f in Files)
            if (path == "/api-assets/" + f.Key || path == "/download/" + f.Key)
            {
                Send(s, 200, "application/octet-stream", f.Value);
                return;
            }
        Send(s, 404, "text/plain", Encoding.UTF8.GetBytes("no such file"));
    }

    string ReleaseJson(string tag, string notes, bool withAssets)
    {
        StringBuilder assets = new StringBuilder();
        if (withAssets)
            foreach (KeyValuePair<string, byte[]> f in Files)
            {
                if (assets.Length > 0) assets.Append(',');
                assets.AppendFormat("{{\"name\":\"{0}\",\"url\":\"{1}/api-assets/{0}\",\"browser_download_url\":\"{1}/download/{0}\",\"size\":{2}}}",
                    JsonEscape(f.Key), Base, f.Value.Length);
            }
        return "{\"tag_name\":\"" + JsonEscape(tag) + "\",\"html_url\":\"" + Base + "/release\",\"body\":\"" + JsonEscape(notes) + "\",\"assets\":[" + assets + "]}";
    }

    static string JsonEscape(string s)
    {
        return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "\\n");
    }

    static void Send(NetworkStream s, int code, string type, byte[] body)
    {
        string head = "HTTP/1.1 " + code + (code == 200 ? " OK" : " Not Found") + "\r\nContent-Type: " + type +
                      "\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n";
        byte[] h = Encoding.ASCII.GetBytes(head);
        s.Write(h, 0, h.Length);
        s.Write(body, 0, body.Length);
        s.Flush();
    }

    public void Dispose()
    {
        stopping = true;
        listener.Stop();
    }
}
