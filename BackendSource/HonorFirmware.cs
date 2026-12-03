using System;
using System.IO;
using System.Linq;
using System.Management;
using System.Diagnostics;
using System.Threading;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using HonorControl.Shared;

internal static class HonorFirmware {
    [StructLayout(LayoutKind.Sequential)] struct PowerStatus { public byte Ac,Flags,Percent,Reserved;public uint Life,FullLife; }
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out PowerStatus status);
    static readonly string Root=AppDomain.CurrentDomain.BaseDirectory;
    static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
    static FanMap fanMap;
    static string FanMapPath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"HonorControl","DeviceState","fan-level-map.txt"); } }
    static FanMap CurrentFanMap(){
        if(fanMap==null)fanMap=LoadFanMapFile();
        return fanMap;
    }
    static FanMap LoadFanMapFile(){
        try{
            if(File.Exists(FanMapPath)){
                var map=FanProfile.Parse(File.ReadAllLines(FanMapPath));
                if(map.Version==FanProfile.MapVersion)return map;
            }
        }catch{}
        return new FanMap();
    }
    static void SaveFanMapFile(FanMap map){
        try{
            Directory.CreateDirectory(Path.GetDirectoryName(FanMapPath));
            File.WriteAllLines(FanMapPath,FanProfile.Serialize(map));
            fanMap=map;
        }catch{}
    }
    public static bool Handles(string command){return command.StartsWith("firmware-")||command.StartsWith("fan-")||command.StartsWith("charge-")||command.StartsWith("gpu-")||command.StartsWith("dtt-")||command.StartsWith("keyboard-")||command=="touchpad-status"||command=="mic-light-muted"||command=="mic-light-active";}
    internal sealed class Session : IDisposable {
        ManagementObject instance; Mutex mutex;bool locked;
        bool fanReadDetected;byte fanReadSub;
        internal string FirmwareInstance {get;private set;}
        internal bool FanPreferenceRestored {get;private set;}
        public Session() {
            FanPreferenceRestored=true;
            mutex=new Mutex(false,@"Local\HonorStandalone.Firmware");
            try{locked=mutex.WaitOne(5000);}catch(AbandonedMutexException){locked=true;}
            if(!locked){mutex.Dispose();throw new TimeoutException("Another hardware operation is in progress.");}
            try {
                var scope=new ManagementScope(@"\\.\root\wmi");scope.Options.EnablePrivileges=true;scope.Connect();
                using(var query=new ManagementObjectSearcher(scope,new ObjectQuery("SELECT * FROM OemWMIMethod")))using(var items=query.Get()){
                    var methods=items.Cast<ManagementObject>().ToArray();
                    var selected=SelectMethodInstance(methods);
                    if(selected==null)throw new InvalidOperationException("No HONOR HWMI method instance was found. OemWMIMethod instances: "+DescribeMethodInstances(methods));
                    FirmwareInstance=Convert.ToString(selected["InstanceName"]);
                    instance=new ManagementObject(selected.Path);
                }
            }catch{Dispose();throw;}
        }
        public byte[] Call(byte main,byte sub,byte index,byte parameter=0) {
            var command=new byte[64];command[0]=main;command[1]=sub;command[2]=index;command[3]=parameter;
            using(var input=instance.GetMethodParameters("OemWMIfun")){
                input["u8Input"]=command;
                using(var reply=instance.InvokeMethod("OemWMIfun",input,null)){
                    var data=reply["u8Output"] as byte[];
                    if(data==null||data.Length<2||data[0]!=0)throw new InvalidOperationException("Firmware rejected "+BitConverter.ToString(command,0,3));
                    return data;
                }
            }
        }
        public int Mode(){return Call(4,14,0)[1];}
        // DRA-XX reports the selector through 7/13. DRB-P reports 0 at 7/13 and
        // exposes the selector through 7/11 (0x0B), so the readback command is
        // detected per machine instead of being fixed to the older subcommand.
        public int FanSelector(){
            if(!fanReadDetected)DetectFanRead();
            return Call(7,fanReadSub,0)[1];
        }
        internal int CurrentFanReadSub(){
            if(!fanReadDetected)DetectFanRead();
            return fanReadSub;
        }
        void DetectFanRead(){
            fanReadDetected=true;
            fanReadSub=DefaultFanReadSub();
            int value;
            bool readable=TryReadFanValue(fanReadSub,out value);
            if(readable&&(value!=0||IsKnownFanSelector(value)))return;
            foreach(byte sub in new byte[]{0x0B,0x0D,0x0A}){
                if(sub==fanReadSub)continue;
                if(TryReadFanValue(sub,out value)&&IsKnownFanSelector(value)){fanReadSub=sub;return;}
            }
            if(!readable)
                foreach(byte sub in new byte[]{0x0B,0x0D,0x0A}){
                    if(sub==fanReadSub)continue;
                    if(TryReadFanValue(sub,out value)&&value!=0){fanReadSub=sub;return;}
                }
        }
        static bool IsKnownFanSelector(int value){
            return value==0xA0||(value>=0xAA&&value<=0xAD);
        }
        static byte DefaultFanReadSub(){
            var platform=PlatformProfile.Read();
            return String.Equals(platform.Model,"DRB-P",StringComparison.OrdinalIgnoreCase)?(byte)0x0B:(byte)0x0D;
        }
        bool TryReadFanValue(byte sub,out int value){
            value=0;
            try{value=Call(7,sub,0)[1];return true;}catch{return false;}
        }
        private const int IconKeysFirst = 1, StandardFKeysFirst = 2;
        public object KeyboardSnapshot(){CheckPlatform();int value=Call(4,6,0)[1];if(value!=IconKeysFirst&&value!=StandardFKeysFirst)throw new InvalidOperationException("Unknown Fn keyboard state.");return new{FnStateCode=value,StandardFKeys=value==StandardFKeysFirst};}
        // The Fn row is written only when the user changes it here. This build no
        // longer keeps a saved default and re-applies it at sign-in: that write ran
        // on every start and silently undid an Fn tap the user had just made, so the
        // firmware state stayed pinned to a stale choice. The app now reports the
        // firmware state instead of imposing one.
        public object KeyboardMode(string command){
            CheckPlatform();
            int value=command=="keyboard-fkeys"?StandardFKeysFirst:command=="keyboard-icons"?IconKeysFirst:0;
            if(value!=1&&value!=2)throw new ArgumentException("Unknown Fn keyboard mode.");
            int original=Call(4,6,0)[1];if(original!=1&&original!=2)throw new InvalidOperationException("Unknown original Fn keyboard state.");
            if(value==original)return KeyboardSnapshot();
            try{
                Call(4,7,(byte)value);
                for(int attempt=0;attempt<10;attempt++){
                    Thread.Sleep(80);
                    if(Call(4,6,0)[1]==value)return KeyboardSnapshot();
                }
                throw new InvalidOperationException("Fn keyboard mode readback did not match.");
            }catch{Call(4,7,(byte)original);throw;}
        }
        public object GpuSnapshot(){
            CheckPlatform();
            int state=Call(6,42,0)[1];
            int support=Call(6,43,0)[1];
            string[] outputs=WindowsColor.OutputAdapters();
            return new {StateCode=state,HotPlugSupported=support==3,ActiveOutputAdapters=outputs};
        }
        public object SetGpu(bool enabled,bool force=false){
            CheckPlatform();
            if(!enabled)NvidiaBoost.Restore();
            if(Call(6,43,0)[1]!=3)throw new InvalidOperationException("GPU hot-plug is unsupported on this configuration.");
            int state=Call(6,42,0)[1];
            if(enabled&&state==0){
                Call(6,41,0xAA,1);
                for(int attempt=0;attempt<20;attempt++){Thread.Sleep(250);state=Call(6,42,0)[1];if(state==1||state==4)return GpuSnapshot();}
                throw new InvalidOperationException("The discrete GPU has not completed its power-on transition.");
            }
            if(!enabled&&state!=0){
                if(Mode()==3)throw new InvalidOperationException("Select Smart or Performance before integrated-only GPU mode.");
                WindowsColor.RequireIntelOutput();
                if(state!=1&&!(force&&state==4))throw new InvalidOperationException("The discrete GPU is busy or changing state. Waiting for applications to release it.");
                Call(6,41,0xAA,force?(byte)2:(byte)0);
                for(int attempt=0;attempt<20;attempt++){
                    Thread.Sleep(250);state=Call(6,42,0)[1];
                    if(state==0)return GpuSnapshot();
                    if(state==4&&!force)break;
                }
                Call(6,41,0xAA,1);
                throw new InvalidOperationException("The discrete GPU could not be turned off. Dual-GPU operation has been requested again.");
            }
            if(state==2||state==3)throw new InvalidOperationException("The discrete GPU is changing state.");
            return GpuSnapshot();
        }
        public object PolicySnapshot(){
            CheckPlatform();
            var odv=new int[9];
            for(byte index=0;index<odv.Length;index++)odv[index]=Call(3,14,index)[1];
            var charge=Call(3,22,0);
            return new {ModeCode=Mode(),DttOdv=odv,ChargeMode=charge[1],ChargeActivityCode=charge[2],ChargeStartPercent=charge[3],ChargeStopPercent=charge[4]};
        }
        public object ChargeSnapshot(){
            CheckPlatform();
            var data=Call(3,17,0);
            if(data.Length<3)throw new InvalidDataException("Short charge threshold reply.");
            return new {ChargeStartPercent=data[1],ChargeStopPercent=data[2]};
        }
        public object SetCharge(byte start,byte stop){
            CheckPlatform();
            var before=Call(3,17,0);
            if(before.Length<3||before[1]>before[2]||before[2]>100)throw new InvalidOperationException("Unexpected original charging thresholds.");
            if(before[1]!=start||before[2]!=stop){
                try { WriteCharge(start,stop); }
                catch { WriteCharge(before[1],before[2]); throw; }
            }
            return ChargeSnapshot();
        }
        private void WriteCharge(byte start,byte stop){
            Call(3,16,start,stop);
            for(int attempt=0;attempt<8;attempt++){
                Thread.Sleep(100);
                var readback=Call(3,17,0);
                if(readback.Length>=3&&readback[1]==start&&readback[2]==stop)return;
            }
            throw new InvalidOperationException("Charging thresholds did not match the request.");
        }
        public int Word(byte main,byte sub,byte index,int offset){var data=Call(main,sub,index);if(data.Length<offset+2)throw new InvalidDataException("Short firmware reply.");return data[offset]|(data[offset+1]<<8);}
        public object Snapshot(){
            int mode=Mode();var f0=Call(2,8,0);var f1=Call(2,8,1);var temp=Call(2,2,0);
            int jack=Word(6,60,0,1),v0=Word(2,9,0,2),v1=Word(2,9,1,2),a0=Word(2,9,16,2),a1=Word(2,9,17,2);
            double watts=v0>0?v0*(double)a0/1000000.0:v1*(double)a1/1000000.0;
            PowerStatus power;
            bool fanPower=GetSystemPowerStatus(out power)&&power.Ac==1&&power.Percent!=255&&power.Percent>=20;
            int fanLevels=!fanPower?0:jack==1||watts>=199?5:watts>=135?3:0;
            int selector=FanSelector();
            int fanPreset=mode==3?FanProfile.LevelForSelector(selector,CurrentFanMap()):0;
            return new {Backend="Windows ACPI WMI",FirmwareInstance=FirmwareInstance,ModeCode=mode,Mode=ModeName(mode),CpuCelsius=temp[1]==0?(int)temp[2]:-(int)temp[2],Fan0ActualRpm=f0[1]+256*f0[2],Fan0TargetRpm=f0[3]+256*f0[4],Fan1ActualRpm=f1[1]+256*f1[2],Fan1TargetRpm=f1[3]+256*f1[4],BarrelJackPresent=jack==1,PdAdapterWatts=watts,FanPresetLevelsAvailable=fanLevels,FanPreset=fanPreset,FanSelector=selector,HonorPerformanceHosts=Process.GetProcessesByName("HnPerformanceCenter").Length+Process.GetProcessesByName("HnPerfPowerNexus").Length};
        }
        public void CheckPlatform(){
            var platform=PlatformProfile.Read();
            if(!platform.ModelSupported())throw new InvalidOperationException("Writes are limited to the verified DRA-XX and DRB-P platforms. Detected model: "+(platform.Model.Length==0?"unknown":platform.Model)+".");
            if(!platform.BiosAccepted())throw new InvalidOperationException("Firmware writes are verified on "+PlatformProfile.SupportedSummary()+". Detected BIOS: "+(platform.Bios.Length==0?"unknown":platform.Bios)+".");
        }
        public bool Barrel(){return Word(6,60,0,1)==1;}
        public double PdWatts(){int v0=Word(2,9,0,2);return v0>0?v0*(double)Word(2,9,16,2)/1000000.0:Word(2,9,1,2)*(double)Word(2,9,17,2)/1000000.0;}
        public void CheckPower(bool hunter){
            PowerStatus status;if(!GetSystemPowerStatus(out status)||status.Ac!=1||status.Percent==255||status.Percent<20)throw new InvalidOperationException("AC power and at least 20% battery are required.");
            if(hunter&&!Barrel()&&PdWatts()<135)throw new InvalidOperationException("HUNTER requires the supported barrel supply or >=135W PD adapter.");
        }
        public void SetMode(int target){
            if(target!=0&&target!=1&&target!=3)throw new ArgumentException("Unknown performance mode.");
            CheckPlatform();if(target!=0)CheckPower(target==3);
            int before=Mode();
            if(target!=before)DttPolicy.Restore(this);
            if(target==3)SetGpu(true);
            Call(4,15,(byte)target);
            for(int attempt=0;attempt<10;attempt++){
                Thread.Sleep(250);
                if(Mode()!=target)continue;
                if(target==3&&before!=3){
                    string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"HonorControl","DeviceState","last-fan-level.txt");
                    int preference;
                    if(!File.Exists(path)||!Int32.TryParse(File.ReadAllText(path).Trim(),out preference)||preference<1||preference>5)preference=5;
                    if(!Barrel()&&PdWatts()<199)preference=Math.Min(preference,3);
                    FanPreferenceRestored=SetFanLevel(preference);
                }
                return;
            }
            throw new InvalidOperationException("Firmware mode did not match the request.");
        }
        // HUNTER fan tables differ across BIOS releases: the selector readback can lag
        // the mode transition or report a different value for the same preset. Write
        // and verify with retries, then learn the level -> readback mapping once and
        // persist it. An already-applied HUNTER mode is never rolled back for a fan miss.
        internal bool SetFanLevel(int level){
            byte selector=(byte)FanProfile.SelectorForLevel(level);
            if(selector==0)return false;
            FanMap map=CurrentFanMap();
            if(TryWriteFanLevel(level,selector,map))return true;
            if(map.Probed&&(map.Readback.Count==0||map.Readback.ContainsKey(level)))return false;
            if(!LearnFanLevelMap())return false;
            return TryWriteFanLevel(level,selector,CurrentFanMap());
        }
        bool TryWriteFanLevel(int level,byte selector,FanMap map){
            int expected=FanProfile.ExpectedReadback(level,map);
            for(int round=0;round<2;round++){
                try{Call(7,8,selector);}catch{return false;}
                for(int attempt=0;attempt<8;attempt++){
                    Thread.Sleep(150);
                    if(FanSelector()==expected)return true;
                }
            }
            return false;
        }
        internal bool LearnFanLevelMap(){
            var learned=new FanMap();learned.Version=FanProfile.MapVersion;learned.Probed=true;
            bool complete=false;
            try{
                if(Mode()==3){
                    int maxLevel=!Barrel()&&PdWatts()<199?3:FanProfile.Selectors.Length;
                    var observed=new Dictionary<int,int>();
                    bool accepted=true;
                    for(int level=1;level<=maxLevel;level++){
                        byte selector=(byte)FanProfile.SelectorForLevel(level);
                        try{Call(7,8,selector);}catch{accepted=false;break;}
                        observed[level]=WaitFanReadback(selector);
                    }
                    if(accepted&&observed.Count==maxLevel&&observed.Values.Distinct().Count()==maxLevel){
                        foreach(var pair in observed)learned.Readback[pair.Key]=pair.Value;
                        complete=true;
                    }
                }
            }catch{}
            SaveFanMapFile(learned);
            return complete;
        }
        int WaitFanReadback(int fallback){
            int previous=-1;
            Thread.Sleep(500);
            for(int attempt=0;attempt<6;attempt++){
                Thread.Sleep(200);
                int value;
                try{value=FanSelector();}catch{return fallback;}
                if(attempt>0&&value==previous)return value;
                previous=value;
            }
            return previous>=0?previous:fallback;
        }
        // Controlled support probe: write the verified selector values through the
        // legacy write command and report every candidate readback register, fan RPM
        // and the write reply. Used to adapt a new BIOS fan table without guessing.
        internal object FanProbe(){
            var baseline=new List<object>();
            for(byte sub=9;sub<=13;sub++)baseline.Add(new{Command="07-"+sub.ToString("X2"),Value=ReadFanRegister(sub)});
            int baselineSelector=ReadFanRegister(0x0B);
            var candidates=new List<byte>();
            foreach(byte value in FanProfile.Selectors)candidates.Add(value);
            for(byte value=0xA0;value<=0xA5;value++)if(!candidates.Contains(value))candidates.Add(value);
            var steps=new List<object>();
            foreach(byte selector in candidates){
                try{
                    var reply=Call(7,8,selector);
                    Thread.Sleep(500);
                    var registers=new List<object>();
                    for(byte sub=9;sub<=13;sub++)registers.Add(new{Command="07-"+sub.ToString("X2"),Value=ReadFanRegister(sub)});
                    var f0=Call(2,8,0);
                    steps.Add(new{Selector=selector,Reply=reply[1],Fan0ActualRpm=f0[1]+256*f0[2],Fan0TargetRpm=f0[3]+256*f0[4],Registers=registers});
                }catch(Exception ex){steps.Add(new{Selector=selector,Error=ex.Message});}
            }
            try{if(baselineSelector>=0)Call(7,8,(byte)baselineSelector);}catch{}
            var map=CurrentFanMap();
            return new{ReadSub=CurrentFanReadSub(),MapVersion=map.Version,Probed=map.Probed,Readback=map.Readback,Baseline=baseline,Steps=steps};
        }
        int ReadFanRegister(byte sub){
            try{return Call(7,sub,0)[1];}catch{return -1;}
        }
        public void Dispose(){if(instance!=null){instance.Dispose();instance=null;}if(mutex!=null){if(locked)mutex.ReleaseMutex();mutex.Dispose();mutex=null;locked=false;}}
    }
    // DRB-P may expose more than one HWMI method block. The verified DRA-XX block
    // is HWMI_0, so rank candidates by instance ordinal and confirm an ambiguous
    // choice with a read-only mode query before accepting it.
    internal static ManagementObject SelectMethodInstance(ManagementObject[] methods){
        var candidates=new List<ManagementObject>();
        foreach(var method in methods)if(PlatformProfile.IsHwmiInstance(Convert.ToString(method["InstanceName"])))candidates.Add(method);
        if(candidates.Count>0){
            candidates.Sort((left,right)=>PlatformProfile.HwmiInstanceOrdinal(Convert.ToString(left["InstanceName"])).CompareTo(PlatformProfile.HwmiInstanceOrdinal(Convert.ToString(right["InstanceName"]))));
            if(candidates.Count==1)return candidates[0];
            foreach(var candidate in candidates)if(ProbeMethod(candidate))return candidate;
            return candidates[0];
        }
        // Unknown instance naming: only accept a unique block that answers the read-only probe.
        var responders=new List<ManagementObject>();
        foreach(var method in methods)if(ProbeMethod(method))responders.Add(method);
        return responders.Count==1?responders[0]:null;
    }
    static bool ProbeMethod(ManagementObject method){
        try{
            var command=new byte[64];command[0]=4;command[1]=14;command[2]=0;
            using(var input=method.GetMethodParameters("OemWMIfun")){
                input["u8Input"]=command;
                using(var reply=method.InvokeMethod("OemWMIfun",input,null)){
                    var data=reply["u8Output"] as byte[];
                    return data!=null&&data.Length>=2&&data[0]==0;
                }
            }
        }catch{return false;}
    }
    static int ReadValue(ManagementObject method,byte main,byte sub){
        try{
            var command=new byte[64];command[0]=main;command[1]=sub;
            using(var input=method.GetMethodParameters("OemWMIfun")){
                input["u8Input"]=command;
                using(var reply=method.InvokeMethod("OemWMIfun",input,null)){
                    var data=reply["u8Output"] as byte[];
                    if(data==null||data.Length<2||data[0]!=0)return -1;
                    return data[1];
                }
            }
        }catch{return -1;}
    }
    internal static string DescribeMethodInstances(ManagementObject[] methods){
        var names=new List<string>();
        foreach(var method in methods){string name=Convert.ToString(method["InstanceName"]);if(!String.IsNullOrEmpty(name))names.Add(name);}
        if(names.Count==0)return "none";
        string text=String.Join(", ",names.ToArray());
        return text.Length>600?text.Substring(0,600)+"...":text;
    }
    static string ModeName(int mode){return mode==0?"Smart":mode==1?"Performance":mode==3?"HUNTER":"Unknown";}
    // Read-only support command: reports every OemWMIMethod instance, whether it
    // answers the mode-read probe, and which one this build would select.
    static object Diagnostics(){
        var platform=PlatformProfile.Read();
        var report=new Dictionary<string,object>();
        report["Platform"]=new{Model=platform.Model,Bios=platform.Bios,ModelSupported=platform.ModelSupported(),BiosAccepted=platform.BiosAccepted()};
        try{
            var scope=new ManagementScope(@"\\.\root\wmi");scope.Options.EnablePrivileges=true;scope.Connect();
            try{
                using(var schema=new ManagementClass(scope,new ManagementPath("OemWMIMethod"),null)){
                    var classMethods=new List<string>();
                    var classMethodDetails=new List<object>();
                    foreach(MethodData method in schema.Methods)classMethods.Add(method.Name);
                    foreach(MethodData method in schema.Methods)
                        try{
                            var inputs=new List<string>();
                            if(method.InParameters!=null)foreach(PropertyData property in method.InParameters.Properties)inputs.Add(property.Name);
                            var outputs=new List<string>();
                            if(method.OutParameters!=null)foreach(PropertyData property in method.OutParameters.Properties)outputs.Add(property.Name);
                            classMethodDetails.Add(new{Name=method.Name,In=inputs,Out=outputs});
                        }catch(Exception ex){classMethodDetails.Add(new{Name=method.Name,Error=ex.Message});}
                    var classProperties=new List<string>();
                    foreach(PropertyData property in schema.Properties)classProperties.Add(property.Name);
                    report["ClassMethods"]=classMethods;
                    report["ClassMethodDetails"]=classMethodDetails;
                    report["ClassProperties"]=classProperties;
                }
            }catch(Exception ex){report["ClassSchemaError"]=ex.Message;}
            using(var query=new ManagementObjectSearcher(scope,new ObjectQuery("SELECT * FROM OemWMIMethod")))using(var items=query.Get()){
                var methods=items.Cast<ManagementObject>().ToArray();
                var entries=new List<object>();
                foreach(var method in methods){
                    string name=Convert.ToString(method["InstanceName"]);
                    entries.Add(new{InstanceName=name,IsHwmi=PlatformProfile.IsHwmiInstance(name),Ordinal=PlatformProfile.HwmiInstanceOrdinal(name),ReadProbe=ProbeMethod(method)});
                }
                var selected=SelectMethodInstance(methods);
                report["MethodCount"]=methods.Length;
                report["Methods"]=entries;
                report["Selected"]=selected==null?null:Convert.ToString(selected["InstanceName"]);
                if(selected!=null){
                    report["Mode"]=ReadValue(selected,4,14);
                    report["FanSelector"]=ReadValue(selected,7,0x0B);
                    report["FanSelectorLegacy"]=ReadValue(selected,7,0x0D);
                    var map=CurrentFanMap();
                    report["FanMap"]=new{Version=map.Version,Probed=map.Probed,Readback=map.Readback};
                    var fanScan=new List<object>();
                    for(byte sub=9;sub<=20;sub++)fanScan.Add(new{Command="07-"+sub.ToString("X2"),Value=ReadValue(selected,7,sub)});
                    for(byte sub=0;sub<=16;sub++)fanScan.Add(new{Command="02-"+sub.ToString("X2"),Value=ReadValue(selected,2,sub)});
                    report["FanReadScan"]=fanScan;
                }
            }
        }catch(Exception ex){report["Error"]=ex.Message;}
        return report;
    }
    public static object Execute(string command){
        if(command=="firmware-diag")return Diagnostics();
        using(var session=new Session()){
            if(command.StartsWith("dtt-"))return DttPolicy.Execute(session,command);
            if(command.StartsWith("gpu-clock-"))return NvidiaBoost.Execute(session,command);
            if(command=="firmware-status")return session.Snapshot();
            if(command=="touchpad-status"){
                session.CheckPlatform();
                int value=session.Call(2,15,0)[1];
                if(value!=0&&value!=1)throw new InvalidOperationException("Unknown touchpad status.");
                return new{TouchpadCode=value};
            }
            if(command=="mic-light-muted"||command=="mic-light-active"){
                session.CheckPlatform();
                bool muted=command=="mic-light-muted";
                session.Call(4,11,muted?(byte)1:(byte)0);
                return new{Accepted=true};
            }
            if(command=="keyboard-status")return session.KeyboardSnapshot();
            if(command.StartsWith("keyboard-"))return session.KeyboardMode(command);
            if(command=="firmware-mode")return new {ModeCode=session.Mode()};
            if(command=="firmware-policy")return session.PolicySnapshot();
            if(command=="firmware-fan-learn"){
                session.CheckPlatform();session.CheckPower(true);
                if(session.Mode()!=3)throw new InvalidOperationException("Select HUNTER mode before learning fan presets.");
                bool learned=session.LearnFanLevelMap();
                var learnedMap=CurrentFanMap();
                return new{FanMapLearned=learned,Version=learnedMap.Version,Probed=learnedMap.Probed,Readback=learnedMap.Readback,Status=session.Snapshot()};
            }
            if(command=="firmware-fan-probe"){
                session.CheckPlatform();session.CheckPower(true);
                if(session.Mode()!=3)throw new InvalidOperationException("Select HUNTER mode before probing fan presets.");
                return session.FanProbe();
            }
            if(command=="charge-status")return session.ChargeSnapshot();
            if(command=="charge-home")return session.SetCharge(40,70);
            if(command=="charge-office")return session.SetCharge(70,90);
            if(command=="charge-travel")return session.SetCharge(95,100);
            if(command=="gpu-status")return session.GpuSnapshot();
            if(command=="gpu-dual")return session.SetGpu(true);
            if(command=="gpu-integrated")return session.SetGpu(false);
            if(command=="gpu-force-integrated")return session.SetGpu(false,true);
            if(command.StartsWith("fan-")){
                int level;if(!Int32.TryParse(command.Substring(4),out level)||level<1||level>5)throw new ArgumentException("Fan level must be 1..5.");
                session.CheckPlatform();session.CheckPower(true);if(session.Mode()!=3)throw new InvalidOperationException("Select HUNTER mode before a manual fan preset.");
                if(level>3&&!session.Barrel()&&session.PdWatts()<199)throw new InvalidOperationException("Fan presets 4 and 5 require the supported 200W supply.");
                if(!session.SetFanLevel(level))throw new InvalidOperationException("Fan-selector readback did not match.");
                Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"HonorControl","DeviceState"));File.WriteAllText(Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"HonorControl","DeviceState"),"last-fan-level.txt"),level.ToString());
                Thread.Sleep(500);
                return new {RequestedFanPreset=level,FirmwareSelectorReadbackVerified=true,RpmTargetChangeVerified=false,Note="Firmware varies fan RPM with load; preset acknowledgement is separate from RPM response.",Status=session.Snapshot()};
            }
            int target=command=="firmware-smart"?0:command=="firmware-performance"?1:command=="firmware-hunter"?3:-1;
            if(target<0)throw new ArgumentException("Unknown firmware command.");
            int before=session.Mode();
            try{session.SetMode(target);Thread.Sleep(500);if(session.Mode()!=target)throw new InvalidOperationException("Mode was overwritten after transition.");return new {RequestedMode=ModeName(target),Verified=true,PreviousMode=ModeName(before),FanPreferenceRestored=session.FanPreferenceRestored,Status=session.Snapshot()};}
            catch{if(before==0||before==1||before==3)session.SetMode(before);throw;}
        }
    }
    public static int Menu(){
        var platform=PlatformProfile.Read();
        while(true){
            Console.WriteLine("\nIndependent HONOR firmware control - "+(platform.Model.Length==0?"unknown model":platform.Model)+" / BIOS "+(platform.Bios.Length==0?"unknown":platform.Bios));
            Console.WriteLine("1 Smart    2 Performance    3 HUNTER    4 Read sensors");
            Console.WriteLine("5 Fan preset 1..5    Q Exit");
            string choice=(Console.ReadLine()??"q").Trim().ToLowerInvariant();if(choice=="q")return 0;
            string command=choice=="1"?"firmware-smart":choice=="2"?"firmware-performance":choice=="3"?"firmware-hunter":choice=="4"?"firmware-status":null;
            if(choice=="5"){Console.Write("Fan preset (1..5): ");command="fan-"+(Console.ReadLine()??"").Trim();}
            if(command==null)continue;
            try{Console.WriteLine(Json.Serialize(Execute(command)));}catch(Exception ex){Console.WriteLine(Json.Serialize(new{Error=ex.Message}));}
        }
    }
}
