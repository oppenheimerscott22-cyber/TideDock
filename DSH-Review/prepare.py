import zipfile, pathlib, subprocess, os,sys,shutil,hashlib
P=pathlib.Path
os.chdir(P(__file__).resolve().parent)
sdk=P(os.environ["LOCALAPPDATA"])/'Android/Sdk'
b=sdk/'build-tools/36.0.0'
j=P('C:/Program Files/Java/jdk-17')
os.environ['JAVA_HOME']=str(j)
jar=sdk/'platforms/android-34/android.jar'
cache=P(os.environ.get('TIDE_APK_CACHE','.')).resolve()
cache.mkdir(parents=True,exist_ok=True)
def run(*args):subprocess.run([str(cache/x) if x in ('unsigned.apk','aligned.apk') else str(x) for x in args],check=True)
assert hashlib.sha256(P('base.apk').read_bytes()).hexdigest()=='3b0e0b085ecba828899734c3562da7435e4966c98603fc5cf26e633991d376e5'
version,build='0.16.3',59
def shell_current():
 if not P('shell.apk').is_file():return False
 info=subprocess.check_output([str(b/'aapt.exe'),'dump','badging','shell.apk']).splitlines()[0].decode('utf8','replace')
 return all(x in info for x in ("package: name='io.oppen.tide.mobile'",f"versionCode='{build}'",f"versionName='{version}'"))
if True:
 f=P('full/AndroidManifest.xml')
 if not P('stock.xml').exists():shutil.copy(f,'stock.xml')
 s=P('stock.xml').read_text('utf8')
 y=P('full/apktool.yml')
 import re
 y.write_text(re.sub(r'(?m)^  versionName: .*$', f'  versionName: {version}',
    re.sub(r'(?m)^  versionCode: .*$', f'  versionCode: {build}',y.read_text('utf8'))),'utf8')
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
