(cd "$1" || exit; c=$2
umask 077; d='staging launcher-update-state launcher-versions staging/launcher'; for p in $d; do
  [[ ! -L $p && ( ! -e $p || -d $p && -O $p ) ]] && ! mountpoint -q "$p" || { echo "$p"; exit 4; }
done; for p in $d; do [[ ! -d $p ]] || chmod go-w -- "$p" || exit; done
for i in 1 2; do ./UeDtLauncher run --no-launch --config "$c" || exit; done
a=$(./UeDtLauncher --active-launcher-path --config "$c") && "$a" update-check --config "$c" )
