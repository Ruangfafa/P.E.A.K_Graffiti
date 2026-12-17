using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using PeakGraffiti;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

double time=0;
void Assert(bool ok, string what)
{
    if(!ok) throw new Exception(what);
    Console.WriteLine("PASS "+what);
}
var peers=new List<(StickerSync sync,List<Spray> list)>();
void Join()
{
    var list=new List<Spray>();
    peers.Add((new StickerSync(list,new Transform(), msg=>throw new Exception(msg)),list));
    int actor=peers.Count;
    PhotonNetwork.CurrentRoom.Players[actor]=new Player {ActorNumber=actor};
    PhotonNetwork.Clients[actor]=new LoadBalancingClient();
}
void Switch(int actor)
{
    PhotonNetwork.LocalPlayer=PhotonNetwork.CurrentRoom.Players[actor];
    PhotonNetwork.NetworkingClient=PhotonNetwork.Clients[actor];
}
void Step(int count)
{
    for(int n=0;n<count;n++)
    {
        time+=.06;
        PhotonNetwork.ServerTimestamp=unchecked(int.MaxValue-1200+(int)(time*1000));
        for(int i=0;i<peers.Count;i++) { Switch(i+1); peers[i].sync.Tick(time); }
    }
}
string source=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".png");
var bytes=new byte[182013];
new Random(17).NextBytes(bytes);
new byte[]{137,80,78,71,13,10,26,10}.CopyTo(bytes,0);
File.WriteAllBytes(source,bytes);
Spray Place(int actor)
{
    Switch(actor);
    var m=new Media(null,null) {Texture=new Texture(), Path=source, Stamp=File.GetLastWriteTimeUtc(source).Ticks};
    var s=new Spray(m) {Placement=new Placement(new Vector3(2,3,1),new Vector3(0,1,0),new Vector3(0,0,1),1,.5f,new Transform())};
    s.Confirm(time);
    peers[actor-1].sync.Commit(s,60);
    return s;
}
try
{
    Join(); Step(2); var first=Place(1);
    PhotonNetwork.FailOneBlock=true;
    Join(); Step(8);
    Assert(peers[1].list.Count==1 && peers[1].list[0].Remote,"late join and preview");
    Step(125);
    var downloaded=peers[1].list[0].Media.Path;
    Assert(!PhotonNetwork.FailOneBlock && File.ReadAllBytes(downloaded).SequenceEqual(bytes),"interrupted multi-window transfer resumed");
    Place(2); Place(1); Step(100);
    foreach(var p in peers)
        Assert(p.list.Select(s=>s.Actor).SequenceEqual(new[]{1,1,2}),"stable order with timestamp wrap and simultaneous placement");
    Assert(peers[0].list[2].Remote && File.ReadAllBytes(peers[0].list[2].Media.Path).SequenceEqual(bytes),"reverse transfer");
    Spray.MapReady=false;
    Join(); Step(6);
    Assert(peers[2].list.Count==0,"wait for map surfaces");
    Spray.MapReady=true;
    Step(40);
    Assert(peers[2].list.Count==3,"late join restores after map loads");
    Switch(1); peers[0].sync.Fade(first); Step(2);
    Assert(peers[1].list[0].Lifetime.Fading,"owner fade propagation");
    PhotonNetwork.CurrentRoom=null;
    foreach(var p in peers) p.sync.Tick(time);
    Assert(peers.All(p=>p.list.Count==0) && !File.Exists(downloaded),"leave room and clean temporary media");
}
finally
{
    foreach(var p in peers) p.sync.Dispose();
    File.Delete(source);
}
