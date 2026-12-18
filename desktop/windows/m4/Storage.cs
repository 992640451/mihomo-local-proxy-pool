using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Generators;

namespace ProxyPortManager
{
    // Show only deliberately authored errors. SQL, YAML and HTTP exceptions may contain credentials.
    internal sealed class UserError : Exception
    {
        internal UserError(string reason) : base(reason) {}
    }

    internal static class Files
    {
        internal static string Resource(string name)
        {
            using (var reader = new StreamReader(typeof(Files).Assembly.GetManifestResourceStream(name)))
                return reader.ReadToEnd();
        }
        internal static JObject Parse(string json)
        {
            using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None, MaxDepth = 64 })
                return JObject.Load(reader);
        }
        internal static JObject Read(string file)
        {
            return File.Exists(file) ? Parse(File.ReadAllText(file)) : new JObject();
        }
        internal static string Json(object value) { return JsonConvert.SerializeObject(value); }
        internal static void Save(string file, object value)
        {
            string temp = file + ".tmp";
            using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var bytes = Encoding.UTF8.GetBytes(Json(value));
                output.Write(bytes,0,bytes.Length);
                output.Flush(true);
            }
            if (File.Exists(file)) File.Replace(temp,file,null);
            else File.Move(temp,file);
        }
        internal static long Now { get { return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); } }
    }

    internal sealed partial class SecretBox
    {
        readonly byte[] key;
        internal SecretBox(string master) { key = Hash(master); }
        static byte[] Hash(string text)
        {
            using (var hash = SHA256.Create()) return hash.ComputeHash(Encoding.UTF8.GetBytes(text));
        }
        internal static string Hex(string text) { return BitConverter.ToString(Hash(text)).Replace("-","").ToLowerInvariant(); }
        static byte[] Random(int length)
        {
            var bytes = new byte[length];
            using (var generator = RandomNumberGenerator.Create()) generator.GetBytes(bytes);
            return bytes;
        }
        static string Encode(byte[] bytes) { return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_'); }
        static byte[] Decode(string s) { return Convert.FromBase64String(s.Replace('-','+').Replace('_','/').PadRight((s.Length+3)/4*4,'=')); }
        internal static string Token() { return Encode(Random(32)); }
        byte[] Transform(bool encrypt, byte[] nonce, byte[] bytes, byte[] associated=null)
        {
            var cipher = new GcmBlockCipher(new AesEngine());
            cipher.Init(encrypt,new AeadParameters(new KeyParameter(key),128,nonce,associated));
            var output = new byte[cipher.GetOutputSize(bytes.Length)];
            int written = cipher.ProcessBytes(bytes,0,bytes.Length,output,0);
            cipher.DoFinal(output,written);
            return output;
        }
        internal string Seal(string value)
        {
            if (value == null) return null;
            var iv = Random(12);
            byte[] output = Transform(true,iv,Encoding.UTF8.GetBytes(value));
            int length = output.Length-16;
            return "v1."+Encode(iv)+"."+Encode(output.Skip(length).ToArray())+"."+Encode(output.Take(length).ToArray());
        }
        internal string Open(string value)
        {
            if (value == null) return null;
            var parts = value.Split('.');
            if (parts.Length != 4 || parts[0] != "v1" || Decode(parts[2]).Length != 16) throw new InvalidDataException();
            return Encoding.UTF8.GetString(Transform(false,Decode(parts[1]),Decode(parts[3]).Concat(Decode(parts[2])).ToArray()));
        }
        internal static bool Matches(JObject account, JObject input)
        {
            var result = SCrypt.Generate(Encoding.UTF8.GetBytes((string)input["password"] ?? ""),
                Encoding.UTF8.GetBytes((string)account["passwordSalt"]),16384,8,1,64);
            var hex = (string)account["passwordHash"];
            if (hex.Length != 128) return false;
            int diff = 0;
            for (int i=0;i<64;i++) diff |= result[i] ^ Convert.ToByte(hex.Substring(2*i,2),16);
            return diff == 0 && (string)input["username"] == (string)account["username"];
        }
    }

    // All seven databases are owned by the session. Commands, timers and HTTP
    // requests take the same session lock. Parameters are bound, never interpolated.
    internal sealed class Database : IDisposable
    {
        const string Lib = "winsqlite3.dll";
        [DllImport(Lib,CharSet=CharSet.Unicode,ExactSpelling=true)] static extern int sqlite3_open16(string file,out IntPtr db);
        [DllImport(Lib)] static extern int sqlite3_close(IntPtr db);
        [DllImport(Lib,CharSet=CharSet.Unicode,ExactSpelling=true)] static extern int sqlite3_prepare16_v2(IntPtr db,string sql,int size,out IntPtr stmt,IntPtr tail);
        [DllImport(Lib)] static extern int sqlite3_finalize(IntPtr stmt);
        [DllImport(Lib)] static extern int sqlite3_step(IntPtr stmt);
        [DllImport(Lib)] static extern int sqlite3_bind_null(IntPtr stmt,int index);
        [DllImport(Lib)] static extern int sqlite3_bind_int64(IntPtr stmt,int index,long n);
        [DllImport(Lib,CharSet=CharSet.Unicode,ExactSpelling=true)] static extern int sqlite3_bind_text16(IntPtr stmt,int index,string value,int length,IntPtr destructor);
        [DllImport(Lib)] static extern int sqlite3_column_count(IntPtr stmt);
        [DllImport(Lib)] static extern int sqlite3_column_type(IntPtr stmt,int index);
        [DllImport(Lib)] static extern long sqlite3_column_int64(IntPtr stmt,int index);
        [DllImport(Lib)] static extern IntPtr sqlite3_column_name16(IntPtr stmt,int index);
        [DllImport(Lib)] static extern IntPtr sqlite3_column_text16(IntPtr stmt,int index);
        [DllImport(Lib)] static extern IntPtr sqlite3_errmsg16(IntPtr db);
        IntPtr db;
        [DllImport(Lib)] static extern int sqlite3_open_v2(byte[] file,out IntPtr db,int flags,IntPtr vfs);
        internal Database(string file)
        {
            try
            {
                Check(sqlite3_open_v2(Encoding.UTF8.GetBytes(file+"\0"),out db,1,IntPtr.Zero));
                Query("PRAGMA trusted_schema=OFF");
                Query("PRAGMA query_only=ON");
            }
            catch { Dispose(); throw; }
        }
        void Check(int code)
        {
            if (code != 0) throw new InvalidDataException(Marshal.PtrToStringUni(sqlite3_errmsg16(db)));
        }
        internal Database(string file, JToken schema)
        {
            try
            {
                Check(sqlite3_open16(file,out db));
                Query("PRAGMA foreign_keys=ON");
                long v = (long)One("PRAGMA user_version")["user_version"];
                if (v == 0) Transaction(() => {
                    foreach (string sql in schema) Query(sql);
                    Query("PRAGMA user_version=1");
                });
                else if (v != 1) throw new UserError("数据库版本不匹配，已停止打开。");
            }
            catch { Dispose(); throw; }
        }

        internal List<JObject> Query(string sql,params object[] args)
        {
            IntPtr stmt;
            Check(sqlite3_prepare16_v2(db,sql,-1,out stmt,IntPtr.Zero));
            try
            {
                for (int i=0; i<args.Length;i++)
                {
                    var value = args[i];
                    if (value == null) Check(sqlite3_bind_null(stmt,i+1));
                    else if (value is string) Check(sqlite3_bind_text16(stmt,i+1,(string)value,-1,new IntPtr(-1)));
                    else Check(sqlite3_bind_int64(stmt,i+1,Convert.ToInt64(value)));
                }
                var rows = new List<JObject>();
                int rc;
                while ((rc = sqlite3_step(stmt)) == 100)
                {
                    var row = new JObject();
                    for (int i=0;i<sqlite3_column_count(stmt);i++)
                    {
                        string name = Marshal.PtrToStringUni(sqlite3_column_name16(stmt,i));
                        if (sqlite3_column_type(stmt,i)==1) row[name]=sqlite3_column_int64(stmt,i);
                        else row[name]=Marshal.PtrToStringUni(sqlite3_column_text16(stmt,i));
                    }
                    rows.Add(row);
                }
                if (rc != 101) Check(rc);
                return rows;
            }
            finally { sqlite3_finalize(stmt); }
        }

        internal JObject One(string sql,params object[] args) { return Query(sql,args).FirstOrDefault(); }
        internal void Transaction(Action work)
        {
            Query("BEGIN IMMEDIATE");
            try { work(); Query("COMMIT"); }
            catch { Query("ROLLBACK"); throw; }
        }
        public void Dispose() { if (db != IntPtr.Zero) sqlite3_close(db); db = IntPtr.Zero; }
    }
}
