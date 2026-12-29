using System;
using System.Linq;
using System.Collections.Generic;
using J=System.Collections.Generic.Dictionary<string,object>;
using SW=SolidWorks.Interop.sldworks;

internal sealed partial class Session {
    static double[][] Vectors(J step,string key){
        return step.Arr(key).Select(v=>Json.AsArray(v).Select(t=>Convert.ToDouble(t)).ToArray()).ToArray();
    }
    static void CheckFields(J a,string keys){
        var white=keys.Split(' ');
        foreach(string key in a.Keys) Require(white.Contains(key),"步骤中有不适用的字段 "+key);
    }
    internal static J[] ValidateSteps(J a,bool fromExisting){
        var steps=a.Arr("steps").Cast<J>().ToArray();
        Require(fromExisting || steps[0].Str("op")=="boss","新零件的第一步必须是 boss。");
        int i=0;
        foreach(var st in steps){
            string op=st.Str("op"),shape=st.Str("shape");i++;
            if(op=="fillet" || op=="chamfer"){
                CheckFields(st,"label op size_mm edge_points_mm");
                Require(st.Num("size_mm")>0&&st.Arr("edge_points_mm").Length>0,"倒角或圆角需要尺寸和棱边上的取样点。");
            }else{
                string allowed="op label plane shape offset_mm depth_mm reverse through_all ";
                Require(op=="cut"||op=="boss","只接受 boss 或 cut。");
                Require(st.Bool("through_all")?op=="cut"&&!st.ContainsKey("depth_mm"):st.Num("depth_mm")>0,"请明确深度，贯穿切除时省略深度。");
                Require(!String.IsNullOrEmpty(shape),"请明确截面 shape。");
                if(shape=="circle"){CheckFields(st,allowed+"x_mm y_mm diameter_mm");Require(st.Num("diameter_mm")>0,"圆需要直径。");}
                if(shape=="rectangle"){CheckFields(st,allowed+"x_mm y_mm width_mm height_mm");Require(st.Num("width_mm")>0&&st.Num("height_mm")>0,"矩形需要宽度和高度。");}
                if(shape=="polygon"){
                    CheckFields(st,allowed+"vertices_mm");
                    var p=Vectors(st,"vertices_mm");
                    Require(p.Length>=3,"封闭多边形至少需 3 个点。");
                    double area2=0;
                    for(int j=0;j<p.Length;j++){
                        var u=p[j];var v=p[(j+1)%p.Length];
                        Require(!Near(u[0],v[0])||!Near(u[1],v[1]),"多边形相邻点重复，请勿重复首点。");
                        area2+=u[0]*v[1]-v[0]*u[1];
                    }
                    Require(Math.Abs(area2)>1e-5,"轮廓面积为零。");
                }
            }
            string tag=st.Str("label","特征"+i);
            Require(!tag.Any(c=>char.IsControl(c)||"\"<>|/?*\\:@".Contains(c)) && tag==tag.Trim(),"特征名无效。");
        }
        return steps;
    }
    internal void Polygon(double[][] points){
        var sm=Sm;bool old=sm.AddToDB;
        try{
            sm.AddToDB=true;
            for(int j=0;j<points.Length;j++){
                double[] p=points[j],q=points[(j+1)%points.Length];
                var line=sm.CreateLine(p[0]*mm,p[1]*mm,0,q[0]*mm,q[1]*mm,0);
                Require(line!=null,"多边形边创建失败。");
            }
        }finally{sm.AddToDB=old;}
        Notes.Add("多边形按给定顶点绘制，可在草图中继续约束或标注。");
    }
    internal void EdgeFeature(J st,string label){
        CheckActive();Doc.ClearSelection2(true);
        var edges=Bodies().SelectMany(b=>Items((object)b.GetEdges()).Cast<SW.IEdge>()).ToList();
        Require(edges.Count<=2500,"棱边过多，请简化模型。");
        var selected=new HashSet<SW.IEdge>();
        foreach(double[] p in Vectors(st,"edge_points_mm")){
            var hits=edges.Where(e=>{
                var closest=Dbl((object)e.GetClosestPointOn(p[0]*mm,p[1]*mm,p[2]*mm));
                return closest.Length>=3&&Enumerable.Range(0,3).All(i=>Near(closest[i]*1000,p[i],0.005));
            }).ToList();
            Require(hits.Count==1&&selected.Add(hits[0]),"每个取样点须在一条未重复的棱边内部，不能是端点。匹配数："+hits.Count);
        }
        foreach(var e in selected)Require(((SW.IEntity)e).Select4(true,null),"选择棱边失败。");
        var size=st.Num("size_mm")*mm;
        SW.IFeature f;
        if(st.Str("op")=="fillet")f=(SW.IFeature)Doc.FeatureManager.FeatureFillet3(2,size,0,0,0,0,0,null,null,null,null,null,null,null);
        else f=Doc.FeatureManager.InsertFeatureChamfer(0,1,size,Math.PI/4,0,0,0,0);
        Named(f,label);Doc.ClearSelection2(true);
    }
    internal void Build(J[] steps){
        int idx=0;
        foreach(var step in steps){
            string op=step.Str("op"),label=step.Str("label","特征"+(++idx));
            double prev=Volume();
            try{
                if(op=="fillet"||op=="chamfer")EdgeFeature(step,label);
                else{
                    string plane=step.Str("plane","front");
                    var sf=Begin(label+"轮廓",plane=="top"?1:plane=="right"?2:0);
                    double x=step.Num("x_mm"),y=step.Num("y_mm");
                    switch(step.Str("shape")){
                        case "circle":Circle(x,y,step.Num("diameter_mm"),"直径","中心X","中心Y");break;
                        case "rectangle":BoxProfile(x,y,step.Num("width_mm"),step.Num("height_mm"));break;
                        case "polygon":Polygon(Vectors(step,"vertices_mm"));break;
                    }
                    End(sf);
                    Extrude(sf,label,step.Num("depth_mm",1),op=="cut",step.Bool("through_all"),step.Num("offset_mm"),step.Bool("reverse"),true,"深度");
                }
                Require(Doc.EditRebuild3()&&Bodies().Length==1,"本工具仅生成单实体，检查轮廓是否连通。");
                double now=Volume();
                Require(op=="boss"?now>prev:op=="cut"?now<prev:!Near(now,prev,1e-8),"特征未按预期改变体积，请检查切除方向和相交范围。");
            }catch(Exception e){throw new InvalidOperationException("第 "+idx+" 步 "+label+" 失败。"+e.Message,e);}
        }
        Iso();
    }
}
