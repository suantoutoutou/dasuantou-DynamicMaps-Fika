from pathlib import Path
import tempfile,subprocess
p=Path(__file__).resolve().parent
s=(p.parent/'SceneCache.cs').read_text(encoding='utf8')
step=s[s.index('        if(walkStack.Count>0)'):s.index('        if(currentRoot!=null)')]
node=s[s.index('    private struct WalkNode'):s.index('    private static RaidSceneIndex sceneIndex')]
code="""class Program{
class Transform{
 public List<Transform> children=new();
 public Transform gameObject=>this;
 public int childCount=>children.Count;
 public Transform GetChild(int i)=>children[i];
}
static Transform? root=null;
static List<WalkNode> walkStack=new();
static int walkNodes,index;
static HashSet<Transform> seen=new();
static void IndexSceneNode(Transform t,int n)=>seen.Add(t);
static void SceneCacheWarn(Exception e)=>throw e;
"""+node+"""
static bool Next(){
"""+step+"""
return false;}
static void Main(){
var rng=new Random(1234);
for(int i=0;i<10000;i++){
 var tree=new Transform();
 for(int h=0;h<i%48;h++)tree.children.Add(new());
 seen.Clear();walkStack.Add(new(tree));int steps=0;
 while(Next()){
  if(++steps>400)throw new Exception("no progress");
  if(tree.childCount>0&&rng.Next(4)==0)tree.children.RemoveAt(rng.Next(tree.childCount));
 }
 if(!seen.Contains(tree)||tree.children.Any(t=>!seen.Contains(t)))throw new Exception("missed survivor");
}
Console.WriteLine("PASS 10000 shrinking hierarchy walks");
}}
"""
with tempfile.TemporaryDirectory() as temp:
 t=Path(temp)
 for f in ['test.csproj','NuGet.Config']:(t/f).write_bytes((p/'Sync'/f).read_bytes())
 (t/'Program.cs').write_text(code,encoding='utf8')
 subprocess.run(['dotnet','run','-c','Release'],cwd=t,check=True)
