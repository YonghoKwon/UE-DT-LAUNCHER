(r=$1
c=$2
[[ -O $r && $(realpath -e -- "$r") = "$r" ]] && cd -- "$r" || exit 4
[[ -O $c && -f $c && $(realpath -e -- "$c") = "$c" && -O UeDtLauncher ]] || exit 4
u=./UeDtLauncher; [[ -f $u && ! -L $u ]] && "$u" doctor --online --config "$c" >/dev/null || exit
umask 077; d='staging launcher-update-state launcher-versions staging/launcher'; for p in $d; do
  [[ ! -L $p && ( ! -e $p || -d $p && -O $p ) ]] && ! mountpoint -q "$p" || { echo "$p"; exit 4; }
done; for p in $d; do [[ ! -d $p ]] || chmod go-w -- "$p" || exit; done
for i in 1 2; do ./UeDtLauncher run --no-launch --config "$c" || exit; done
a=$(./UeDtLauncher --active-launcher-path --config "$c") && "$a" update-check --config "$c" )
