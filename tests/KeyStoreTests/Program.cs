using System.Security.Cryptography;
using System.Text;
using QuickTranslate;

// Only disposable test values are used. Never open the application's key path.
const string first = "sk-FAKE-TEST-CREDENTIAL-A";
const string next = "TEST-ONLY.another_format+123/=";
string sandbox = Path.Combine(AppContext.BaseDirectory, "fixtures-" + Guid.NewGuid().ToString("N"));
string file = Path.Combine(sandbox, "fake.dpapi");
var store = new ApiKeyStore(file);
int checks = 0;

void Check(bool correct, string label)
{
    if (!correct) throw new Exception(label);
    checks++;
}

void Reject(Action action)
{
    try { action(); }
    catch (InvalidOperationException ex)
    {
        Check(ex.InnerException == null && ex.Message.Contains("API Key", StringComparison.Ordinal) &&
            !ex.Message.Contains(first, StringComparison.Ordinal) && !ex.Message.Contains(next, StringComparison.Ordinal) &&
            !ex.Message.Contains(sandbox, StringComparison.Ordinal), "Storage error leaked information");
        return;
    }
    throw new Exception("Expected failure");
}

Check(store.Read() == null, "Missing key");
store.Clear();
Check(!Directory.Exists(sandbox), "Read or clear created storage");
Check(ApiKeyStore.Validate("  " + first + "  ") == first, "Outer spaces");
Check(ApiKeyStore.Validate(next) == next, "Flexible key length or format");
foreach (string bad in new[] { null!, "", " ", "short key", "k\nv", "éclair", "\u00a0key", "key密", "key\0",
    "key\t", "key\r\n", "a\u007f", first + "\r\nAuthorization: " + next, new string('x', 4097) })
    Reject(() => store.Save(bad));
Check(!Directory.Exists(sandbox), "Invalid value touched disk");

store.Save(" " + first + " ");
Check(new ApiKeyStore(file).Read() == first, "Current user roundtrip");
byte[] raw = File.ReadAllBytes(file);
Check(raw.AsSpan().IndexOf(Encoding.UTF8.GetBytes(first)) < 0 &&
    raw.AsSpan().IndexOf(Encoding.Unicode.GetBytes(first)) < 0, "Unencrypted key");
Check(Encoding.ASCII.GetString(ProtectedData.Unprotect(raw, DataProtectionScope.CurrentUser,
    "QuickTranslate.DeepSeek.ApiKey.v1"u8)) == first, "Not a current-user DPAPI blob");
store.Save(first);
Check(!File.ReadAllBytes(file).SequenceEqual(raw), "Repeated encryption should be randomized");
Reject(() => store.Save(first + "\n"));
Check(store.Read() == first, "Validation failure overwrote original");

using (var locked = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
{
    Reject(() => store.Read());
    Reject(() => store.Save(next));
    Reject(store.Clear);
}
Check(store.Read() == first, "Failed replacement damaged original");
Check(Directory.EnumerateFiles(sandbox, "*.tmp").All(p => new FileInfo(p).Length == 0), "Failed staging retained data");
store.Save(next);
Check(store.Read() == next, "Replacement failed");

raw[^1] ^= 0x01;
File.WriteAllBytes(file, raw);
Reject(() => store.Read());
File.WriteAllBytes(file, ProtectedData.Protect("a fake value"u8, DataProtectionScope.CurrentUser, "another-app"u8));
Reject(() => store.Read());
File.WriteAllBytes(file, new byte[65537]);
Reject(() => store.Read());
store.Clear();
Check(store.Read() == null && new FileInfo(file).Length == 0, "Clear did not reset broken storage");
store.Save(first);
store.Clear();
store.Clear();
Check(new ApiKeyStore(file).Read() == null, "Clear persisted key");
Console.WriteLine($"Passed {checks} key validation, DPAPI, failure recovery and clear checks.");
