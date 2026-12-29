// stdio-only tools server. No network listener, macro runner, or arbitrary shell entry.
using System;
using System.IO;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;
using System.Threading;
using J=System.Collections.Generic.Dictionary<string,object>;

internal static class Json {
    static readonly JavaScriptSerializer codec=new JavaScriptSerializer{MaxJsonLength=4194304, RecursionLimit=70};
    internal static string Encode(object x){return codec.Serialize(x);}
    internal static J Read(string s){return codec.Deserialize<J>(s);}
    internal static string Str(this J obj,string key,string fallback=""){return obj.ContainsKey(key)?(string)obj[key]:fallback;}
    internal static double Num(this J obj,string key,double fallback=0){return obj.ContainsKey(key)?Convert.ToDouble(obj[key],CultureInfo.InvariantCulture):fallback;}
    internal static bool Bool(this J obj,string key,bool fallback=false){return obj.ContainsKey(key)?(bool)obj[key]:fallback;}
    internal static object[] Arr(this J obj,string key){return obj.ContainsKey(key)?AsArray(obj[key]):new object[0];}
    internal static object[] AsArray(object a){if(!(a is IList))throw new ArgumentException("需要数组。");return ((IList)a).Cast<object>().ToArray();}
    internal static J Obj(this J obj,string key){return obj.ContainsKey(key)?(J)obj[key]:new J();}
    static void Need(bool test,string where){if(!test)throw new ArgumentException("参数错误："+where);}
    internal static void Validate(J schema,object val,string key){
        Need(val!=null,key+" 不接受 null。无值时请省略可选字段。");
        switch(schema.Str("type")){
            case "object":
                Need(val is J,key+" 需要对象");var o=(J)val;var rules=schema.Obj("properties");
                foreach(string k in schema.Arr("required"))Need(o.ContainsKey(k),key+" 缺少 "+k);
                foreach(string k in o.Keys){Need(rules.ContainsKey(k),key+" 不存在字段 "+k);Validate((J)rules[k],o[k],key+"."+k);}
                break;
            case "boolean":Need(val is bool,key+" 需要布尔值");break;
            case "string":
                Need(val is string && ((string)val).Length>=schema.Num("minLength",1)&&((string)val).Length<=schema.Num("maxLength",512),key+" 字符串长度不符");
                if(schema.ContainsKey("enum"))Need(schema.Arr("enum").Contains(val),key+" 可选 "+string.Join(", ",schema.Arr("enum").Cast<string>()));
                break;
            case "integer":case "number":
                Need(val is int||val is decimal||val is long||val is double,key+" 需要数值");
                double num=Convert.ToDouble(val,CultureInfo.InvariantCulture);
                Need(!double.IsInfinity(num)&&!double.IsNaN(num)&&num>=schema.Num("minimum",-1e5)&&num<=schema.Num("maximum",1e5),key+" 越界");
                if(schema.Str("type")=="integer")Need(num==Math.Truncate(num),key+" 需要整数");break;
            case "array":
                var a=AsArray(val);
                Need(a.Length>=schema.Num("minItems",0)&&a.Length<=schema.Num("maxItems",128),key+" 数量不符");
                for(int i=0;i<a.Length;i++)Validate(schema.Obj("items"),a[i],key+"["+i+"]");break;
            default:throw new ArgumentException("未知参数类型。");
        }
    }
}

// SOLIDWORKS is an STA COM server. Retry only calls that COM declined BEFORE execution.
[ComImport, Guid("00000016-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IOleFilter {
    [PreserveSig]int HandleInComingCall(int type,IntPtr task,int tick,IntPtr info);
    [PreserveSig]int RetryRejectedCall(IntPtr task,int tick,int reason);
    [PreserveSig]int MessagePending(IntPtr task,int tick,int pending);
}
sealed class RetryFilter:IOleFilter{
    [DllImport("ole32.dll")] internal static extern int CoRegisterMessageFilter(IOleFilter f,out IOleFilter old);
    public int HandleInComingCall(int type,IntPtr task,int tick,IntPtr info){return 0;}
    public int RetryRejectedCall(IntPtr task,int tick,int reason){return (reason==2&&tick<5000)?140:-1;}
    public int MessagePending(IntPtr task,int tick,int pending){return 2;}
}
static class Server {
    internal const string Version="1.0.0";
    static J[] Tools;
    static object Reply(object result,bool error=false){
        return new {content=new[]{new{type="text",text=Json.Encode(result)}},isError=error};
    }
    static object Dispatch(string name,J args){
        var spec=Tools.SingleOrDefault(t=>t.Str("name")==name);
        if(spec==null)throw new ArgumentException("工具不存在："+name);
        Json.Validate(spec.Obj("inputSchema"),args,name);
        using(var guard=new Mutex(false,@"Local\SolidWorksLocalMCP2024_Cmd")){
            bool obtained=false;
            try{
                try{obtained=guard.WaitOne(1000);}catch(AbandonedMutexException){obtained=true;}
                if(!obtained)throw new InvalidOperationException("另一会话正在操作 SOLIDWORKS，稍后重新检查活动文档。");
                var filter=new RetryFilter();IOleFilter previous,discard;
                int registered=RetryFilter.CoRegisterMessageFilter(filter,out previous);
                try{return Session.Execute(name,args);}
                finally{
                    if(registered==0)RetryFilter.CoRegisterMessageFilter(previous,out discard);
                    GC.KeepAlive(filter);
                }
            }finally{if(obtained)guard.ReleaseMutex();}
        }
    }
    static object Process(J req){
        object id;
        if(!req.TryGetValue("id",out id))return null;
        object ret;
        string method=req.Str("method");
        J p=req.Obj("params");
        switch(method){
        case "initialize":
            string version=p.Str("protocolVersion");
            if(!new[]{"2024-11-05","2025-03-26","2025-06-18","2025-11-25"}.Contains(version))version="2025-11-25";
            ret=new {protocolVersion=version,serverInfo=new{name="solidworks-local",version=Version},capabilities=new{tools=new{listChanged=false}},
             instructions="SOLIDWORKS 2024 桌面版。先使用 sw_status 确认实例和工作目录。尺寸用 mm 和度。对于原件只读检查，修改另建副本。未明确的设计尺寸先说明。操作异常后先检查文件和活动文档，切勿盲目重试写入。"};break;
        case "ping":ret=new{};break;
        case "tools/list":ret=new{tools=Tools};break;
        case "tools/call":
            try{ret=Reply(Dispatch(p.Str("name"),p.Obj("arguments")));}
            catch(Exception ex){
                ret=Reply(new{ok=false,error=ex.Message,code="0x"+ex.HResult.ToString("X8"),next="先用 sw_status 检查活动文档，再核实已创建的文件；若已产生部分特征，请检查后处理，不要直接重复写入。"},true);
            }
            finally{GC.Collect();GC.WaitForPendingFinalizers();}
            break;
        case "resources/list":ret=new {resources=new object[0]};break;
        case "resources/templates/list":ret=new {resourceTemplates=new object[0]};break;
        case "prompts/list":ret=new {prompts=new object[0]};break;
        default:return new{jsonrpc="2.0",id=id,error=new{code=-32601,message="Method not found"}};
        }
        return new{jsonrpc="2.0",id=id,result=ret};
    }
    [STAThread] static int Main(){
        Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
        Console.InputEncoding=new UTF8Encoding(false);Console.OutputEncoding=new UTF8Encoding(false);
        using(var input=Assembly.GetExecutingAssembly().GetManifestResourceStream("tools.json"))
        using(var r=new StreamReader(input,Encoding.UTF8))Tools=Json.Read(r.ReadToEnd()).Arr("tools").Cast<J>().ToArray();
        string line;
        while((line=Console.ReadLine())!=null){
            if(string.IsNullOrWhiteSpace(line))continue;
            J request=null;
            try{
                request=Json.Read(line);var response=Process(request);
                if(response!=null)Console.WriteLine(Json.Encode(response));
            } catch(Exception){
                object id=null;if(request!=null)request.TryGetValue("id",out id);
                Console.WriteLine(Json.Encode(new{jsonrpc="2.0",id=id,error=new{code=request==null?-32700:-32602,message="Invalid JSON-RPC request"}}));
            }
        }
        return 0;
    }
}
