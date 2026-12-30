from pathlib import Path
import os,subprocess,shutil,hashlib,zipfile,re
here=Path(__file__).resolve().parent
src=here.parent/'DSH-Review'
temp=here/'mobile-build'
temp.mkdir(exist_ok=True)
os.chdir(temp)
j=Path(os.environ['JAVA_HOME'])/'bin'
sdk=Path(os.environ['LOCALAPPDATA'])/'Android/Sdk'
b=sdk/'build-tools/36.0.0'
jar=sdk/'platforms/android-34/android.jar'
def run(*a):subprocess.run([str(arg) for arg in a],check=True)
assert hashlib.sha256((src/'base.apk').read_bytes()).hexdigest()=='3b0e0b085ecba828899734c3562da7435e4966c98603fc5cf26e633991d376e5'
full=Path('full')
if not full.exists():
    shutil.copytree(src/'full',full,ignore=shutil.ignore_patterns('build','dist','original','lib','assets','unknown'))
y=re.sub(r'(?m)^  versionName: .*$','  versionName: 0.16.2',re.sub(r'(?m)^  versionCode: .*$','  versionCode: 162',(src/'full/apktool.yml').read_text('utf8')))
(full/'apktool.yml').write_text(y,'utf8')
m=(src/'full/AndroidManifest.xml').read_text('utf8').replace('io.oppen.tide.mobile','io.oppen.tide.mobile.release').replace('io.oppen.tide.mobile.release.Tide','io.oppen.tide.mobile.Tide')
remove='READ_SMS SEND_SMS READ_CALL_LOG READ_CONTACTS ACCESS_FINE_LOCATION ACCESS_COARSE_LOCATION ACCESS_BACKGROUND_LOCATION REQUEST_INSTALL_PACKAGES MANAGE_EXTERNAL_STORAGE QUERY_ALL_PACKAGES WRITE_SETTINGS READ_CALENDAR WRITE_CALENDAR CHANGE_WIFI_STATE ACCESS_NOTIFICATION_POLICY SYSTEM_ALERT_WINDOW READ_EXTERNAL_STORAGE WRITE_EXTERNAL_STORAGE BLUETOOTH_CONNECT'
for perm in remove.split():
    m=re.sub(r'<uses-permission android:name="android.permission\.'+perm+r'"[^>]*/>','',m)
(full/'AndroidManifest.xml').write_text(m,'utf8')
run(j/'java.exe','-jar',src/'apktool.jar','b','full','-o','shell.apk')
for name in ['dex','obj']:Path(name).mkdir(exist_ok=True)
for stale in Path('obj/io/oppen/tide/mobile').glob('Tide*.class'):
    if stale.is_file() and not stale.is_symlink():stale.unlink()
run(j/'javac.exe','-encoding','UTF-8','-source','8','-target','8','-cp',str(jar)+';'+str(src/'zxing.jar'),'-d','obj',src/'Tide.java')
run(j/'jar.exe','cf','link.jar','-C','obj','.')
run(b/'d8.bat','--min-api','29','--lib',jar,'--output','dex','link.jar',src/'zxing.jar')
with zipfile.ZipFile(src/'base.apk') as orig,zipfile.ZipFile('shell.apk') as shell,zipfile.ZipFile('unsigned.apk','w') as out:
    for entry in orig.infolist():
        name=entry.filename
        if name.upper().startswith('META-INF/') and name.upper().endswith(('.SF','.RSA','.DSA','.EC','.MF')):continue
        out.writestr(entry,(shell if name=='AndroidManifest.xml' else orig).read(name))
    out.write('dex/classes.dex','classes5.dex')
    out.write(next(src.glob('DSH-Android-*/LICENSE')),'assets/tide/LICENSE.txt')
    out.writestr('assets/tide/NOTICE.txt','Tide Link 0.16.2, unofficial modification of DSH-Android 0.3.11 (jackwener/DSH-Android). Modified launcher, permissions, manifest, package and added Tide Link. ZXing core copyright ZXing authors. Both Apache License 2.0. Not endorsed by upstream.')
run(b/'zipalign.exe','-P','16','-f','4','unsigned.apk','aligned.apk')
