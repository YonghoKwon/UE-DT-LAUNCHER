(r=$1; u=./UeDtLauncher
c=$2; g=${c%/*}
unset t && t=() && [[ -O $r && $(realpath -e -- "$r") = "$r" ]] && cd -- "$r" || exit 4
[[ -O $c && -f $c && $(realpath -e -- "$c") = "$c" && -O $u && -f $u && ! -L $u && -x $u ]]||exit 4
umask 077; m(){ [[ $(LC_ALL=C mountpoint -- "$1" 2>/dev/null) = *"is not a mountpoint" ]]; }
for p in staging launcher-update-state launcher-versions staging/launcher; do
  [[ -L $p ]]&&exit 4; [[ -e $p ]]||continue; [[ -d $p && -O $p ]]&&m "$p"&&t+=("$r/$p")||exit 4
done; [[ -O $g && ! -L $g && ! -g $g && ! -k $g && ! $g -ef $HOME ]] && m "$g" &&
  o=$(find "$g" -maxdepth 1 ! -user "$UID" -print -quit 2>/dev/null) && [[ -z $o ]] && t+=("$g")
printf '런처 폴더: %s\n설정 파일: %s\n권한을 바꿀 폴더:\n' "$r" "$c"; printf '  %s\n' "${t[@]:-(없음)}"
if ! IFS= read -rp '같은 설치가 맞으면 y를 입력하세요: ' a </dev/tty; then exit 4; fi
[[ $a = y ]] && "$u" doctor --online --config "$c" >/dev/null || exit 4
for p in "${t[@]}"; do [[ ! -L $p ]] && chmod go-w -- "$p" || exit; done
for i in 1 2; do "$u" run --no-launch --config "$c" || exit; done
a=$("$u" --active-launcher-path --config "$c") && "$a" update-check --config "$c")
