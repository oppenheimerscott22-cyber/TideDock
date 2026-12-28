import zipfile, pathlib, subprocess, os,sys,shutil,hashlib
P=pathlib.Path
os.chdir(P(__file__).resolve().parent)
assert hashlib.sha256(P('base.apk').read_bytes()).hexdigest()=='3b0e0b085ecba828899734c3562da7435e4966c98603fc5cf26e633991d376e5'
f=P('full/AndroidManifest.xml')
if not P('stock.xml').exists():shutil.copy(f,'stock.xml')
s=P('stock.xml').read_text('utf8')
old='io.github.jackwener.dsh'
for k in ['package="','android:authorities="','android:taskAffinity="']:
   s=s.replace(k+old,k+'io.oppen.tide.mobile')
s=s.replace(old+'.DYNAMIC_RECEIVER','io.oppen.tide.mobile.DYNAMIC_RECEIVER').replace('android:label="@string/app_name"','android:label="潮汐移动端"')
start=s.index('            <intent-filter>',s.index('android:name="'+old+'.MainActivity"'))
end=s.index('</intent-filter>',start)+len('</intent-filter>')
assert 'LAUNCHER' in s[start:end]
s=s[:start]+s[end:]
s=s.replace('</application>','''<activity android:name="io.oppen.tide.mobile.Tide" android:theme="@android:style/Theme.Material.NoActionBar" android:exported="true" android:label="潮汐移动端" android:configChanges="orientation|screenSize|keyboardHidden">
<intent-filter><action android:name="android.intent.action.MAIN"/><category android:name="android.intent.category.LAUNCHER"/></intent-filter>
<intent-filter><action android:name="android.intent.action.SEND"/><category android:name="android.intent.category.DEFAULT"/><data android:mimeType="image/*"/><data android:mimeType="text/plain"/><data android:mimeType="text/markdown"/><data android:mimeType="application/pdf"/></intent-filter>
</activity></application>''')
s=s.replace('<application ','<uses-permission android:name="android.permission.FOREGROUND_SERVICE_DATA_SYNC"/>\n    <application ').replace('</application>','<service android:name="io.oppen.tide.mobile.Tide$Watch" android:exported="false" android:foregroundServiceType="dataSync"/></application>')
f.write_text(s,'utf8')
