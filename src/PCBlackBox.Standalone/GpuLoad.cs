using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace PCBlackBox
{
    // D3D11 컴퓨트 셰이더로 GPU 부하를 만든다. Windows 기본 DLL 만 쓰므로 추가 설치가 필요 없다.
    // 한 번에 약 10ms 분량만 보내 화면이 멈추거나 정상 GPU 에서 TDR 이 나지 않게 한다.
    class GpuLoad
    {
        private const string Shader = @"
RWStructuredBuffer<float4> data : register(u0);
[numthreads(64,1,1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint k = (id.x + id.y * 4096) & 65535;
    float4 a = data[k] * 0.001 + float4(id.x & 255, 1.1, 2.3, 3.7);
    float4 b = a.wzyx + 0.37;
    [loop] for (uint i = 0; i < 512; i++) { a = mad(a, 0.9973, b); b = mad(b, 0.9951, a * 0.0013); }
    data[k] = a + b;
}";

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ADAPTER_DESC1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
            public uint VendorId, DeviceId, SubSysId, Revision;
            public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
            public uint LuidLow; public int LuidHigh;
            public uint Flags;
        }
        [StructLayout(LayoutKind.Sequential)] struct BUFFER_DESC { public uint ByteWidth, Usage, BindFlags, CPUAccessFlags, MiscFlags, StructureByteStride; }
        [StructLayout(LayoutKind.Sequential)] struct QUERY_DESC { public uint Query, MiscFlags; }

        [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid iid, out IntPtr factory);
        [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, int[] levels, uint levelCount, uint sdk, out IntPtr device, out int level, out IntPtr context);
        [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)] static extern int D3DCompile(byte[] src, UIntPtr len, string name, IntPtr defines, IntPtr include, string entry, string target, uint flags1, uint flags2, out IntPtr code, out IntPtr errors);
        [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int EnumAdapters1Fn(IntPtr self, uint i, out IntPtr adapter);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetDesc1Fn(IntPtr self, out ADAPTER_DESC1 desc);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr BlobPtrFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateBufferFn(IntPtr self, ref BUFFER_DESC desc, IntPtr init, out IntPtr buffer);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateUavFn(IntPtr self, IntPtr resource, IntPtr desc, out IntPtr uav);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateShaderFn(IntPtr self, IntPtr code, UIntPtr len, IntPtr linkage, out IntPtr shader);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateQueryFn(IntPtr self, ref QUERY_DESC desc, out IntPtr query);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int RemovedReasonFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void EndFn(IntPtr self, IntPtr query);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetDataFn(IntPtr self, IntPtr query, out int data, uint size, uint flags);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void DispatchFn(IntPtr self, uint x, uint y, uint z);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void SetUavFn(IntPtr self, uint slot, uint count, ref IntPtr uav, IntPtr counts);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void SetShaderFn(IntPtr self, IntPtr shader, IntPtr instances, uint count);

        private static T Method<T>(IntPtr obj, int slot) where T : class
        {
            IntPtr fn = Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(fn, typeof(T));
        }
        private static void Check(int hr, string what) { if (hr < 0) throw new InvalidOperationException(string.Format("{0} 실패 (0x{1:X8})", what, hr)); }
        private static void Release(IntPtr p) { if (p != IntPtr.Zero) Marshal.Release(p); }

        private int errors;
        private volatile string status = "준비 중";
        public int Errors { get { return Thread.VolatileRead(ref errors); } }
        public string Status { get { return status; } }

        // 전용 메모리가 가장 큰 하드웨어 어댑터(보통 외장 그래픽)
        private static IntPtr PickAdapter(IntPtr factory, out string name)
        {
            var enumFn = Method<EnumAdapters1Fn>(factory, 12);
            IntPtr best = IntPtr.Zero;
            ulong bestMem = 0;
            name = "";
            for (uint i = 0; ; i++)
            {
                IntPtr a;
                if (enumFn(factory, i, out a) < 0) break;
                ADAPTER_DESC1 d;
                bool ok = Method<GetDesc1Fn>(a, 10)(a, out d) >= 0 && (d.Flags & 2) == 0 && d.VendorId != 0x1414;
                if (ok && (best == IntPtr.Zero || d.DedicatedVideoMemory.ToUInt64() > bestMem))
                {
                    Release(best);
                    best = a;
                    bestMem = d.DedicatedVideoMemory.ToUInt64();
                    name = d.Description;
                }
                else Release(a);
            }
            return best;
        }

        // meter: 실제 GPU 사용률. 목표와 차이가 나면 작업 비율을 보정한다.
        public void Loop(int target, Func<float> meter, Func<bool> stopped)
        {
            IntPtr factory = IntPtr.Zero, adapter = IntPtr.Zero, dev = IntPtr.Zero, ctx = IntPtr.Zero, code = IntPtr.Zero, err = IntPtr.Zero;
            IntPtr shader = IntPtr.Zero, buffer = IntPtr.Zero, uav = IntPtr.Zero;
            var queries = new IntPtr[3];
            bool started = false;
            timeBeginPeriod(1);
            try
            {
                Guid iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
                Check(CreateDXGIFactory1(ref iid, out factory), "DXGI");
                string name;
                adapter = PickAdapter(factory, out name);
                if (adapter == IntPtr.Zero) { status = "부하를 걸 GPU 없음"; return; }
                int level;
                Check(D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0, new[] { 0xb000 }, 1, 7, out dev, out level, out ctx), "D3D11");

                byte[] src = Encoding.ASCII.GetBytes(Shader);
                Check(D3DCompile(src, (UIntPtr)src.Length, null, IntPtr.Zero, IntPtr.Zero, "main", "cs_5_0", 0, 0, out code, out err), "셰이더 컴파일");
                IntPtr codePtr = Method<BlobPtrFn>(code, 3)(code);
                UIntPtr codeLen = (UIntPtr)(ulong)Method<BlobPtrFn>(code, 4)(code).ToInt64();
                Check(Method<CreateShaderFn>(dev, 18)(dev, codePtr, codeLen, IntPtr.Zero, out shader), "셰이더 생성");
                var bd = new BUFFER_DESC { ByteWidth = 65536 * 16, BindFlags = 0x80, MiscFlags = 0x40, StructureByteStride = 16 };
                Check(Method<CreateBufferFn>(dev, 3)(dev, ref bd, IntPtr.Zero, out buffer), "버퍼");
                Check(Method<CreateUavFn>(dev, 8)(dev, buffer, IntPtr.Zero, out uav), "UAV");
                for (int i = 0; i < queries.Length; i++)
                {
                    var qd = new QUERY_DESC();
                    Check(Method<CreateQueryFn>(dev, 24)(dev, ref qd, out queries[i]), "쿼리");
                }
                Method<SetShaderFn>(ctx, 69)(ctx, shader, IntPtr.Zero, 0);
                Method<SetUavFn>(ctx, 68)(ctx, 0, 1, ref uav, IntPtr.Zero);
                var dispatch = Method<DispatchFn>(ctx, 41);
                var end = Method<EndFn>(ctx, 28);
                var getData = Method<GetDataFn>(ctx, 29);
                var removed = Method<RemovedReasonFn>(dev, 39);

                started = true;
                status = "부하 중: " + name.Trim();
                // 높은 단계에서는 세 묶음을 겹쳐 보내 GPU 가 쉬는 틈을 없앤다
                int depth = target > 90 ? 3 : 1;
                uint groupsY = 1;
                var sw = Stopwatch.StartNew();
                double idleDebt = 0, last = 0;
                double duty = target, nextTrim = 2000;
                long issued = 0, done = 0;
                while (!stopped())
                {
                    while (issued - done < depth)
                    {
                        dispatch(ctx, 64, groupsY, 1);
                        end(ctx, queries[issued % 3]);
                        issued++;
                        if (issued - done == 1 && depth == 1) last = sw.Elapsed.TotalMilliseconds;
                    }
                    int data, hr;
                    double waitFrom = sw.Elapsed.TotalMilliseconds;
                    while ((hr = getData(ctx, queries[done % 3], out data, 4, 0)) == 1)
                    {
                        Thread.Sleep(1);
                        if (sw.Elapsed.TotalMilliseconds - waitFrom > 15000) { hr = -1; break; }
                    }
                    if (hr < 0 || removed(dev) < 0)
                    {
                        Interlocked.Increment(ref errors);
                        status = "GPU 응답 중지: 부하 중단됨";
                        return;
                    }
                    done++;
                    double now = sw.Elapsed.TotalMilliseconds, batch = now - last;
                    last = now;
                    if (batch < 7 && groupsY < 4096) groupsY = Math.Min(4096u, groupsY + Math.Max(1u, groupsY / 4));
                    else if (batch > 14 && groupsY > 1) groupsY = Math.Max(1u, groupsY - Math.Max(1u, groupsY / 5));

                    if (now >= nextTrim)

                    {

                        nextTrim = now + 1000;

                        float real = meter != null ? meter() : float.NaN;

                        if (!float.IsNaN(real)) duty = Math.Max(5, Math.Min(100, duty + (target - real) * 0.3));

                    }

                    idleDebt += batch * (100 - duty) / duty;
                    if (idleDebt >= 4)
                    {
                        double t0 = sw.Elapsed.TotalMilliseconds;
                        Thread.Sleep((int)Math.Min(idleDebt, 100));
                        double slept = sw.Elapsed.TotalMilliseconds - t0;
                        idleDebt = Math.Max(-50, idleDebt - slept);
                        last += slept;
                    }
                }
                status = name.Trim() + ", 정상 종료";
            }
            catch (Exception ex)
            {
                // 시작 자체를 못 한 것은 하드웨어 오류로 세지 않고 사유만 남긴다
                if (started) Interlocked.Increment(ref errors);
                status = "GPU 부하 불가: " + ex.Message;
            }
            finally
            {
                foreach (IntPtr q in queries) Release(q);
                Release(uav); Release(buffer); Release(shader); Release(err); Release(code);
                Release(ctx); Release(dev); Release(adapter); Release(factory);
                timeEndPeriod(1);
            }
        }
    }
}
