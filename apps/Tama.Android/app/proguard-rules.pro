# JNI 反射调用的桥接类与方法名不可被 R8 混淆或裁剪
-keep class com.tama.app.core.TamaCoreNative {
    *;
}
-keep class com.tama.app.platform.AndroidBiometricBridge {
    *;
}

# WorkManager + Room 在 R8 full mode 下会通过反射调用 *_Impl 与 Worker 构造函数
-keep class * extends androidx.room.RoomDatabase {
    public <init>();
}
-keep class androidx.work.impl.WorkDatabase_Impl {
    <init>();
}
-keep class * extends androidx.work.ListenableWorker {
    public <init>(android.content.Context, androidx.work.WorkerParameters);
}
-keep class * implements androidx.startup.Initializer {
    public <init>();
}
