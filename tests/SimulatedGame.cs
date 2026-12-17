// Offline contract doubles. Run the same room protocol, upload pump and file receiver as the mod.
extern alias PhotonWire;
using System;
using System.IO;
using System.Collections.Generic;
using ExitGames.Client.Photon;
using Photon.Realtime;
using UnityEngine;

namespace ExitGames.Client.Photon
{
    public class EventData { public int Sender; public byte Code; public object CustomData; }
    public struct SendOptions { public static SendOptions SendReliable => default; }
}
namespace Photon.Realtime
{
    public enum ReceiverGroup { Others }
    public class RaiseEventOptions { public int[] TargetActors; public ReceiverGroup Receivers; }
    public class Player { public int ActorNumber; public bool IsInactive; }
    public class Room
    {
        public Dictionary<int, Player> Players = new();
        public int PlayerCount => Players.Count;
    }
    public class LoadBalancingClient
    {
        public event Action<EventData> EventReceived;
        public void Receive(EventData message) => EventReceived?.Invoke(message);
    }
}
namespace Photon.Pun
{
    public class PhotonView : UnityEngine.Object
    {
        public int ViewID;
        public Transform transform;
        public static PhotonView Find(int id) => null;
    }
    public static class PhotonNetwork
    {
        public static int ServerTimestamp;
        public static Room CurrentRoom = new();
        public static bool InRoom => CurrentRoom != null;
        public static bool OfflineMode;
        public static Player LocalPlayer;
        public static LoadBalancingClient NetworkingClient;
        public static readonly Dictionary<int,LoadBalancingClient> Clients = new();
        public static bool FailOneBlock;
        public static bool RaiseEvent(byte code, object data, RaiseEventOptions options, SendOptions send)
        {
            var wire = new PhotonWire::ExitGames.Client.Photon.Protocol18();
            data = wire.Deserialize(wire.Serialize(data));
            int kind = (int)((object[])data)[2];
            if (kind != 0 && options.TargetActors == null) throw new Exception("Unexpected broadcast");
            foreach (var pair in Clients)
            {
                if (pair.Key == LocalPlayer.ActorNumber ||
                    (options.TargetActors != null && !Array.Exists(options.TargetActors, id => id == pair.Key))) continue;
                if (kind == 4 && FailOneBlock && (long)((object[])((object[])data)[3])[1] > 0)
                { FailOneBlock = false; return false; }
                var sender = LocalPlayer;
                LocalPlayer = CurrentRoom.Players[pair.Key];
                try { pair.Value.Receive(new EventData { Sender = sender.ActorNumber, Code = code, CustomData = data }); }
                finally { LocalPlayer = sender; }
            }
            return true;
        }
    }
}
namespace UnityEngine
{
    public class Object
    {
        public static implicit operator bool(Object o) => o != null;
        public static void Destroy(Object o) {}
    }
    public class Transform : Object
    {
        public T GetComponentInParent<T>() => default;
        public Vector3 InverseTransformPoint(Vector3 p) => p;
        public Vector3 InverseTransformDirection(Vector3 p) => p;
        public Vector3 TransformDirection(Vector3 p) => p;
        public Vector3 TransformPoint(Vector3 p) => p;
    }
    public struct Vector3(float a, float b, float c)
    {
        public float x = a, y = b, z = c;
        public float sqrMagnitude => Dot(this,this);
        public static float Dot(Vector3 u, Vector3 v) => u.x*v.x + u.y*v.y + u.z*v.z;
        public static Vector3 operator -(Vector3 u, Vector3 v) => new(u.x-v.x,u.y-v.y,u.z-v.z);
    }
    public enum TextureFormat { RGBA32 }
    public enum TextureWrapMode { Clamp }
    public enum RenderTextureFormat { ARGB32 }
    public class Texture : Object {}
    public struct Rect { public Rect(int x,int y,int w,int h) {} }
    public class Texture2D : Texture
    {
        private readonly byte[] bytes;
        public TextureWrapMode wrapMode;
        public Texture2D(int w,int h,TextureFormat format,bool mip) => bytes=new byte[w*h*4];
        public void ReadPixels(Rect rect, int x, int y, bool update) {}
        public byte[] GetRawTextureData() => bytes;
        public void LoadRawTextureData(byte[] data) => data.CopyTo(bytes,0);
        public void Apply(bool a,bool b) {}
    }
    public static class Graphics { public static void Blit(Texture t, RenderTexture rt) {} }
    public class RenderTexture : Texture
    {
        public static RenderTexture active;
        public static RenderTexture GetTemporary(int w,int h,int d,RenderTextureFormat f) => new();
        public static void ReleaseTemporary(RenderTexture rt) {}
    }
    public static class Application { public static string temporaryCachePath = Path.GetTempPath(); }
}
namespace UnityEngine.SceneManagement
{
    public static class SceneManager { public static (int handle,string name) GetActiveScene() => (1,"Airfield"); }
}
namespace PeakGraffiti
{
    internal class MeshSurface
    {
        internal MeshSurface(Action<string> log) {}
        internal static bool Excluded(Transform t) => false;
        internal void Reset() {}
    }
    internal class Media
    {
        internal readonly Guid Id = Guid.NewGuid();
        internal Texture Texture;
        internal string Path;
        internal long Stamp;
        internal Media(Texture2D thumb, Action<string> warn) => Texture = thumb;
        internal void Load(string path, Transform parent) => Path=path;
        internal void Tick() {}
        internal void Dispose() {}
    }
    internal class Lifetime
    {
        internal bool Fading;
        internal void Fade(double t) => Fading=true;
    }
    internal class Spray
    {
        internal int Actor, Sequence, Timestamp;
        internal float Duration;
        internal bool Remote, Alive=true;
        internal Lifetime Lifetime;
        internal Media Media;
        internal Placement Placement;
        internal Spray(Media media) => Media=media;
        internal static bool MapReady = true;
        internal bool Restore(Placement p,MeshSurface m) { Placement=p; return MapReady; }
        internal void Confirm(double now) => Lifetime = new();
        internal void Dispose() => Alive=false;
    }
}
