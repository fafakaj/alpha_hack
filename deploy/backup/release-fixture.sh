# Sourced by deploy/verify-release.sh inside a disposable project.
create_test_certs() {
    openssl req -x509 -newkey rsa:2048 -nodes -days 2 -subj /CN=release-drill-ca \
        -addext 'basicConstraints=critical,CA:TRUE' -keyout "$tmp/ca.key" -out "$tmp/ca.pem" 2>/dev/null
    local role
    for role in public bank; do
        local dir="$tmp/$role" host="$role.release.test"
        mkdir "$dir"
        openssl req -new -newkey rsa:2048 -nodes -subj "/CN=$host" \
            -keyout "$dir/privkey.pem" -out "$tmp/$role.csr" 2>/dev/null
        openssl x509 -req -in "$tmp/$role.csr" -CA "$tmp/ca.pem" -CAkey "$tmp/ca.key" -CAcreateserial \
            -days 2 -extfile <(printf 'subjectAltName=DNS:%s\nextendedKeyUsage=serverAuth\n' "$host") \
            -out "$dir/fullchain.pem" 2>/dev/null
        # Bind-mounted directory must be readable by nginx uid 101. Its host parent is 0700.
        chmod 0755 "$dir"
        chmod 0444 "$dir/privkey.pem" "$dir/fullchain.pem"
    done
}

check_gateways() {
    local -n stand=$1
    local role service origin expected path address headers
    tls=(curl --silent --show-error --max-time 20 --noproxy '*' --cacert "$tmp/ca.pem")
    for role in public bank; do
        service="gateway-$role"
        origin="https://$role.release.test"
        path="/"
        if [[ $role == bank ]]; then path=/backoffice/; fi
        address=$("${stand[@]}" port "$service" 8443)
        tls+=(--connect-to "$role.release.test:443:$address")
        expected="$origin$path?drill=tls"
        headers=$("${tls[@]}" --fail --retry 6 --retry-connrefused -D - -o /dev/null "$expected" | tr -d '\r')
        grep -Eq '^HTTP/[^ ]+ 200([ ]|$)' <<< "$headers"
        grep -Eiq '^Strict-Transport-Security:.*max-age=[1-9]' <<< "$headers"
        address=$("${stand[@]}" port "$service" 8080)
        test "$("${tls[@]}" -o /dev/null -w '%{http_code} %{redirect_url}' \
            "http://$address$path?drill=tls")" = "308 $expected"
    done
}

bank_login() {
    printf '{"login":"analyst","password":"%s"}' "$RELEASE_ANALYST_PASSWORD" |
        "${tls[@]}" --fail --json @- "$bank/api/v1/backoffice/login" | jq -er .accessToken
}

create_application() {
    local company="$public/api/v1/companies/$inn"
    local password token
    password=$(openssl rand -hex 24)
    token=$(printf '{"password":"%s"}' "$password" | "${tls[@]}" --fail --json @- "$company/registration" | jq -er .accessToken)
    client=("${tls[@]}" --fail -H "Authorization: Bearer $token")
    app_id=$("${client[@]}" --json '{"product":"EXPRESS","amount":800000,"termMonths":24,"purpose":"Оборудование","source":"MANUAL","collateral":false,"umbrella":false,"consents":{"creditBureau":true,"personalData":true,"taxData":true}}' \
        "$company/applications" | jq -er .id)
    app_url="$company/applications/$app_id"
    printf '%%PDF-1.4\n%s\n%%%%EOF\n' "$project" > "$tmp/document.pdf"
    # The worker is still stopped, so this upload always belongs to the submitted application.
    doc_id=$("${client[@]}" -F "file=@$tmp/document.pdf;type=application/pdf" -F kind=OTHER \
        "$app_url/documents" | jq -er '.documents[] | select(.fileName == "document.pdf") | .id')
}

wait_for_application() {
    local expected=$1 state attempt
    for ((attempt=0; attempt<90; attempt++)); do
        state=$("${client[@]}" "$app_url" | jq -er .status)
        if [[ $state == "$expected" ]]; then return 0; fi
        sleep 1
    done
    echo "Expected $expected, got $state for $app_id" >&2
    return 1
}

issue_and_repay() {
    wait_for_application APPROVED
    "${client[@]}" -X POST "$app_url/offer/accept" >/dev/null
    "${client[@]}" -X POST "$app_url/sign" >/dev/null
    wait_for_application DISBURSED
    local loans="$public/api/v1/companies/$inn/loans" quote
    loan_id=$("${client[@]}" "$loans" | jq -er --arg app "$app_id" '.[] | select(.applicationId == $app) | .id')
    quote=$("${client[@]}" --json '{"amount":100000,"mode":"SHORTER_TERM"}' "$loans/$loan_id/early-repayment/quote" |
        jq -ce '{expectedTotal:.total,amount:100000,mode:"SHORTER_TERM"}')
    "${client[@]}" -H "Idempotency-Key: $project-repayment" --json "$quote" "$loans/$loan_id/early-repayment" >/dev/null
}

read_fixture() {
    local token app_number balance
    token=$(bank_login)
    local staff=("${tls[@]}" --fail -H "Authorization: Bearer $token")
    local card="$bank/api/v1/backoffice/applications/$app_id"
    app_number=$("${staff[@]}" "$card" | jq -er --arg app "$app_id" --arg inn "$inn" --arg doc "$doc_id" \
        '.application | select(.id == $app and .companyInn == $inn and .status == "DISBURSED" and any(.documents[]; .id == $doc)) | .number')
    "${staff[@]}" "$card/documents/$doc_id" -o "$tmp/download.pdf"
    cmp "$tmp/document.pdf" "$tmp/download.pdf"
    balance=$("${staff[@]}" "$bank/api/v1/backoffice/loans/$loan_id" | jq -er --arg app "$app_id" --arg loan "$loan_id" \
        'select(.discrepancies == []) | .details.loan | select(.id == $loan and .applicationId == $app and .principalOutstanding > 0 and .principalOutstanding < 800000) | .principalOutstanding')
    jq -nc --arg number "$app_number" --arg app "$app_id" --arg doc "$doc_id" --arg loan "$loan_id" \
        --argjson balance "$balance" --arg sha "$(sha256sum "$tmp/download.pdf" | cut -d' ' -f1)" \
        '{applicationNumber:$number, applicationId:$app, documentId:$doc, loanId:$loan, principalOutstanding:$balance, documentSha256:$sha}'
}
