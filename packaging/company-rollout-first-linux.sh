(r=$1
c=$2
[[ -O $r && $(realpath -e -- "$r") = "$r" ]] && cd -- "$r" || exit 4
[[ -O $c && -f $c && $(realpath -e -- "$c") = "$c" && -O UeDtLauncher ]] || exit 4
u=./UeDtLauncher; [[ -f $u && ! -L $u && -x $u ]] || exit 4
umask 077; d='staging launcher-update-state launcher-versions staging/launcher'; for p in $d; do
  [[ ! -L $p && ( ! -e $p || -d $p && -O $p ) ]] && ! mountpoint -q "$p" || exit 4
done
printf '런처 폴더: %s\n설정 파일: %s\n권한을 바꿀 폴더:\n' "$r" "$c"
for p in $d; do [[ ! -d $p ]] || printf '  %s/%s\n' "$r" "$p"; done
if ! IFS= read -rp '같은 설치가 맞으면 y를 입력하세요: ' answer </dev/tty; then exit 4; fi
[[ $answer = y ]] && "$u" doctor --online --config "$c" >/dev/null || exit 4
for p in $d; do [[ ! -d $p ]] || chmod go-w -- "$p" || exit; done
for i in 1 2; do "$u" run --no-launch --config "$c" || exit; done
a=$("$u" --active-launcher-path --config "$c") && "$a" update-check --config "$c")
