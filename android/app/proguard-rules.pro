# Metodele apelate din JavaScript (harta) trebuie păstrate cu numele lor.
-keepclassmembers class * {
    @android.webkit.JavascriptInterface <methods>;
}
-keepattributes JavascriptInterface

# OkHttp / Okio: referințe opționale la platforme pe care nu rulăm.
-dontwarn okhttp3.internal.platform.**
-dontwarn org.conscrypt.**
-dontwarn org.bouncycastle.**
-dontwarn org.openjsse.**

# Rapoarte de eroare cu numere de linie utile.
-keepattributes SourceFile,LineNumberTable
-renamesourcefileattribute SourceFile
