#include "web_console.h"
#include "offline_flash.h"
#include "uart_bridge.h"
#include "swd_driver.h"
#include "pin_config.h"
#include "board_pins.h"
#include "usb_dap.h"
#include "wifi_config.h"
#include "wifi_manager.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <ctype.h>
#include "esp_log.h"
#include "esp_system.h"
#include "esp_http_server.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"

static const char *TAG = "web_console";

// 主控制台页面 (/)：简洁卡片 + “Wi-Fi 扫描配网”跳转按钮
static const char INDEX_HTML[] =
"<!DOCTYPE html><html lang='zh-CN'><head><meta charset='UTF-8'>"
"<meta name='viewport' content='width=device-width,initial-scale=1'>"
"<title>ESP32-C3 Wireless DAPLink</title>"
"<style>"
"body{font-family:system-ui,-apple-system,sans-serif;background:#0f172a;color:#e2e8f0;margin:0;padding:16px;}"
".card{max-width:500px;margin:0 auto 14px;background:#1e293b;border-radius:14px;padding:18px;box-shadow:0 10px 25px rgba(0,0,0,.35);}"
"h2{margin:0 0 12px;font-size:19px;color:#38bdf8;}"
".grid{display:grid;grid-template-columns:1fr 1fr;gap:8px;margin-bottom:14px;}"
".stat{background:#0f172a;padding:10px 12px;border-radius:10px;}"
".label{font-size:12px;color:#94a3b8;margin-bottom:4px;}"
".val{font-size:15px;font-weight:700;color:#f8fafc;word-break:break-all;}"
".btns{display:grid;grid-template-columns:repeat(4,1fr);gap:6px;margin-bottom:8px;}"
"button,a.btn{display:block;box-sizing:border-box;text-align:center;text-decoration:none;border:none;border-radius:8px;padding:10px 6px;font-size:13px;font-weight:600;cursor:pointer;background:#334155;color:#f8fafc;transition:.15s;}"
"button:hover,a.btn:hover{background:#475569;}"
"button.active{background:#0284c7;color:#fff;}"
"a.primary{background:#0ea5e9;width:100%;padding:12px;font-size:14px;margin-top:8px;}"
"a.primary:hover{background:#0284c7;}"
"button.danger{background:#dc2626;width:100%;padding:11px;font-size:14px;margin-top:6px;}"
"button.danger:hover{background:#b91c1c;}"
".row{display:flex;gap:8px;margin-bottom:10px;}"
"input{width:100%;box-sizing:border-box;padding:9px;border-radius:8px;border:1px solid #334155;background:#0f172a;color:#f8fafc;font-size:13px;}"
".row input{flex:1;}"
".msg{font-size:13px;color:#4ade80;min-height:18px;margin-top:8px;text-align:center;}"
"</style></head><body>"
"<div class='card'>"
"<h2>ESP32-C3 Wireless DAPLink</h2>"
"<div class='grid'>"
"<div class='stat'><div class='label'>串口 1 (端口 8080)</div><div class='val' id='baud1'>-</div></div>"
"<div class='stat'><div class='label'>串口 2 (端口 8081)</div><div class='val' id='baud2'>-</div></div>"
"<div class='stat'><div class='label'>当前 SWD 时钟 (3240)</div><div class='val' id='swd'>-</div></div>"
"<div class='stat'><div class='label'>当前 Wi-Fi</div><div class='val' id='ssid'>-</div></div>"
"</div>"
"<div class='label'>串口 1 波特率（端口 8080，掉电记忆）</div>"
"<div class='btns'>"
"<button onclick='setBaud(1,115200)' id='b1_115200'>115200</button>"
"<button onclick='setBaud(1,460800)' id='b1_460800'>460800</button>"
"<button onclick='setBaud(1,921600)' id='b1_921600'>921600</button>"
"<button onclick='setBaud(1,1500000)' id='b1_1500000'>1.5M</button>"
"</div>"
"<div class='row'>"
"<input id='cb1' type='number' placeholder='串口 1 自定义波特率 (9600~2000000)'>"
"<button onclick='setCustom(1)' style='padding:0 14px;background:#0ea5e9;'>应用</button>"
"</div>"
"<div class='label'>串口 2 波特率（端口 8081，掉电记忆）</div>"
"<div class='btns'>"
"<button onclick='setBaud(2,115200)' id='b2_115200'>115200</button>"
"<button onclick='setBaud(2,460800)' id='b2_460800'>460800</button>"
"<button onclick='setBaud(2,921600)' id='b2_921600'>921600</button>"
"<button onclick='setBaud(2,1500000)' id='b2_1500000'>1.5M</button>"
"</div>"
"<div class='row'>"
"<input id='cb2' type='number' placeholder='串口 2 自定义波特率 (9600~2000000)'>"
"<button onclick='setCustom(2)' style='padding:0 14px;background:#0ea5e9;'>应用</button>"
"</div>"
"<button class='danger' onclick='resetTarget()'>一键硬件复位目标板 (nRESET)</button>"
"<a class='btn primary' href='/wifi'>Wi-Fi 扫描配网 &rarr;</a>"
"<div class='msg' id='msg'></div>"
"</div>"
"<script>"
"function showMsg(t){document.getElementById('msg').innerText=t;}"
"async function refresh(){"
"  try{"
"    const r=await fetch('/api/status');const d=await r.json();"
"    document.getElementById('baud1').innerText=d.baud+' bps';"
"    document.getElementById('baud2').innerText=d.baud2+' bps';"
"    document.getElementById('swd').innerText=(d.swd_hz/1e6).toFixed(1)+' MHz';"
"    document.getElementById('ssid').innerText=d.ssid+(d.ap?' (配网热点)':'');"
"    [115200,460800,921600,1500000].forEach(b=>{"
"      const e1=document.getElementById('b1_'+b);if(e1)e1.className=(d.baud===b)?'active':'';"
"      const e2=document.getElementById('b2_'+b);if(e2)e2.className=(d.baud2===b)?'active':'';"
"    });"
"  }catch(e){}"
"}"
"async function setBaud(ch,b){"
"  const r=await fetch('/api/baud?ch='+ch+'&value='+b,{method:'POST'});const d=await r.json();"
"  if(d.ok){showMsg('串口 '+ch+' 波特率已切换为 '+d.baud+' bps');refresh();}"
"  else{showMsg('切换失败 (范围 9600~2000000)');}"
"}"
"function setCustom(ch){const v=parseInt(document.getElementById('cb'+ch).value);if(v)setBaud(ch,v);}"
"async function resetTarget(){"
"  await fetch('/api/reset',{method:'POST'});showMsg('已发送硬件复位脉冲 (50ms)');"
"}"
"refresh();setInterval(refresh,3000);"
"</script></body></html>";

// 独立 Wi-Fi 扫描配网页面 (/wifi)：自动扫描周边 2.4GHz 热点，点选即可输密码连接
static const char WIFI_PAGE_HTML[] =
"<!DOCTYPE html><html lang='zh-CN'><head><meta charset='UTF-8'>"
"<meta name='viewport' content='width=device-width,initial-scale=1'>"
"<title>Wi-Fi 扫描配网 - C3 DAPLink</title>"
"<style>"
"body{font-family:system-ui,-apple-system,sans-serif;background:#0f172a;color:#e2e8f0;margin:0;padding:16px;}"
".card{max-width:500px;margin:0 auto;background:#1e293b;border-radius:14px;padding:18px;box-shadow:0 10px 25px rgba(0,0,0,.35);}"
".top{display:flex;justify-content:space-between;align-items:center;margin-bottom:14px;}"
"h2{margin:0;font-size:18px;color:#38bdf8;}"
"a.back{color:#94a3b8;text-decoration:none;font-size:13px;padding:6px 10px;background:#0f172a;border-radius:8px;}"
".scanbar{display:flex;justify-content:space-between;align-items:center;margin-bottom:10px;}"
".hint{font-size:12px;color:#94a3b8;}"
"button{border:none;border-radius:8px;padding:9px 14px;font-size:13px;font-weight:600;cursor:pointer;background:#0ea5e9;color:#fff;}"
"button:hover{background:#0284c7;}"
"button:disabled{background:#475569;cursor:not-allowed;}"
".list{max-height:300px;overflow-y:auto;margin-bottom:14px;border:1px solid #334155;border-radius:10px;background:#0f172a;}"
".item{display:flex;justify-content:space-between;align-items:center;padding:12px 14px;border-bottom:1px solid #1e293b;cursor:pointer;transition:.12s;}"
".item:last-child{border-bottom:none;}"
".item:hover{background:#1e293b;}"
".item.sel{background:#0369a1;}"
".name{font-size:14px;font-weight:600;word-break:break-all;}"
".meta{font-size:12px;color:#94a3b8;white-space:nowrap;margin-left:10px;}"
".item.sel .meta{color:#e0f2fe;}"
".panel{display:none;background:#0f172a;padding:14px;border-radius:10px;border:1px solid #0284c7;}"
".selname{font-size:14px;font-weight:700;color:#38bdf8;margin-bottom:10px;}"
"input{width:100%;box-sizing:border-box;padding:10px;border-radius:8px;border:1px solid #334155;background:#1e293b;color:#f8fafc;font-size:14px;margin-bottom:10px;}"
".msg{font-size:13px;color:#4ade80;min-height:20px;margin-top:10px;text-align:center;}"
"</style></head><body>"
"<div class='card'>"
"<div class='top'><h2>Wi-Fi 扫描配网</h2><a class='back' href='/'>&larr; 返回主页</a></div>"
"<div class='scanbar'><span class='hint' id='st'>正在扫描附近 2.4GHz Wi-Fi...</span><button id='scanBtn' onclick='doScan()'>重新扫描</button></div>"
"<div class='list' id='list'></div>"
"<div class='panel' id='panel'>"
"<div class='selname' id='selTitle'>已选择: -</div>"
"<input id='pass' type='password' placeholder='输入该 Wi-Fi 密码（无密码可直接点连接）'>"
"<button style='width:100%;padding:11px;' onclick='connectWifi()'>保存并重启连接此 Wi-Fi</button>"
"</div>"
"<div class='msg' id='msg'></div>"
"</div>"
"<script>"
"let picked='';"
"function sigText(r){return r>-55?'极强':(r>-70?'良好':(r>-82?'一般':'较弱'));}"
"async function doScan(){"
"  const btn=document.getElementById('scanBtn');const st=document.getElementById('st');const list=document.getElementById('list');"
"  btn.disabled=true;st.innerText='正在扫描附近 2.4GHz Wi-Fi...';list.innerHTML='<div class=\"item\"><span class=\"hint\">扫描中，请稍候约 2 秒...</span></div>';"
"  try{"
"    const r=await fetch('/api/wifi_scan');const arr=await r.json();"
"    if(!arr.length){list.innerHTML='<div class=\"item\"><span class=\"hint\">未扫描到 2.4GHz Wi-Fi，请重试</span></div>';st.innerText='扫描完成 (0 个)';}"
"    else{"
"      list.innerHTML='';"
"      arr.forEach(ap=>{"
"        const div=document.createElement('div');div.className='item';"
"        const lock=ap.enc?'🔒 ':'🔓 ';"
"        div.innerHTML='<span class=\"name\">'+lock+ap.ssid.replace(/</g,'&lt;')+'</span><span class=\"meta\">'+sigText(ap.rssi)+' ('+ap.rssi+' dBm)</span>';"
"        div.onclick=()=>selectAp(ap.ssid,ap.enc,div);"
"        list.appendChild(div);"
"      });"
"      st.innerText='共发现 '+arr.length+' 个 2.4GHz 热点，点击选择';"
"    }"
"  }catch(e){st.innerText='扫描失败，请重试';list.innerHTML='';}"
"  btn.disabled=false;"
"}"
"function selectAp(ssid,enc,el){"
"  picked=ssid;"
"  document.querySelectorAll('.item').forEach(x=>x.classList.remove('sel'));"
"  el.classList.add('sel');"
"  document.getElementById('panel').style.display='block';"
"  document.getElementById('selTitle').innerText='已选择: '+ssid+(enc?'':' (开放免密)');"
"  const p=document.getElementById('pass');p.value='';p.placeholder=enc?'请输入 Wi-Fi 密码':'开放热点，可直接点连接';p.focus();"
"}"
"async function connectWifi(){"
"  if(!picked)return;"
"  const p=document.getElementById('pass').value;"
"  const msg=document.getElementById('msg');"
"  msg.innerText='正在保存配置...';"
"  try{"
"    const url='/api/wifi?ssid='+encodeURIComponent(picked)+'&pass='+encodeURIComponent(p);"
"    const r=await fetch(url,{method:'POST'});const d=await r.json();"
"    msg.innerText=d.ok?'已保存! C3 正在重启并连接 ['+picked+']...':'保存失败，请重试';"
"  }catch(e){msg.innerText='请求失败，请检查连接';}"
"}"
"doScan();"
"</script></body></html>";

static int hex_val(char c)
{
    if (c >= '0' && c <= '9') return c - '0';
    if (c >= 'a' && c <= 'f') return c - 'a' + 10;
    if (c >= 'A' && c <= 'F') return c - 'A' + 10;
    return -1;
}

static void url_decode(const char *src, char *dst, size_t dst_size)
{
    size_t di = 0;
    for (size_t si = 0; src[si] && di + 1 < dst_size; si++) {
        if (src[si] == '%' && src[si + 1] && src[si + 2]) {
            int hi = hex_val(src[si + 1]);
            int lo = hex_val(src[si + 2]);
            if (hi >= 0 && lo >= 0) {
                dst[di++] = (char)((hi << 4) | lo);
                si += 2;
                continue;
            }
        } else if (src[si] == '+') {
            dst[di++] = ' ';
            continue;
        }
        dst[di++] = src[si];
    }
    dst[di] = '\0';
}

// 安全转义 JSON 字符串中的引号和反斜杠
static void json_escape(const char *src, char *dst, size_t dst_size)
{
    size_t di = 0;
    for (size_t si = 0; src[si] && di + 2 < dst_size; si++) {
        char c = src[si];
        if (c == '"' || c == '\\') {
            dst[di++] = '\\';
            dst[di++] = c;
        } else if ((unsigned char)c >= 0x20) {
            dst[di++] = c;
        }
    }
    dst[di] = '\0';
}

static void delayed_restart_task(void *arg)
{
    vTaskDelay(pdMS_TO_TICKS(800));
    esp_restart();
}

static esp_err_t index_get_handler(httpd_req_t *req)
{
    httpd_resp_set_type(req, "text/html; charset=utf-8");
    return httpd_resp_send(req, INDEX_HTML, HTTPD_RESP_USE_STRLEN);
}

static esp_err_t wifi_page_get_handler(httpd_req_t *req)
{
    httpd_resp_set_type(req, "text/html; charset=utf-8");
    return httpd_resp_send(req, WIFI_PAGE_HTML, HTTPD_RESP_USE_STRLEN);
}

static esp_err_t wifi_scan_get_handler(httpd_req_t *req)
{
    wifi_scan_item_t items[20];
    int cnt = wifi_manager_scan(items, 20);
    if (cnt < 0) {
        cnt = 0;
    }

    char *json = malloc(2048);
    if (!json) {
        httpd_resp_send_500(req);
        return ESP_FAIL;
    }

    int pos = 0;
    json[pos++] = '[';
    for (int i = 0; i < cnt && pos < 1920; i++) {
        char esc[72];
        json_escape(items[i].ssid, esc, sizeof(esc));
        pos += snprintf(json + pos, 2048 - pos,
                        "%s{\"ssid\":\"%s\",\"rssi\":%d,\"enc\":%s}",
                        (i > 0) ? "," : "",
                        esc,
                        (int)items[i].rssi,
                        items[i].encrypted ? "true" : "false");
    }
    json[pos++] = ']';
    json[pos] = '\0';

    httpd_resp_set_type(req, "application/json; charset=utf-8");
    esp_err_t res = httpd_resp_send(req, json, pos);
    free(json);
    return res;
}

static esp_err_t status_get_handler(httpd_req_t *req)
{
    char ssid[33] = {0};
    char esc_ssid[72] = {0};
    wifi_manager_get_ssid(ssid, sizeof(ssid));
    json_escape(ssid, esc_ssid, sizeof(esc_ssid));

    uint32_t b3 = (UART_BRIDGE_CH_COUNT >= 3) ? uart_bridge_get_baudrate_ch(2) : 0;
    uint32_t b4 = (UART_BRIDGE_CH_COUNT >= 4) ? uart_bridge_get_baudrate_ch(3) : 0;

    char buf[448];
    snprintf(buf, sizeof(buf),
             "{\"chip\":\"%s\",\"uart_count\":%d,\"usb\":%s,"
             "\"baud\":%lu,\"baud2\":%lu,\"baud3\":%lu,\"baud4\":%lu,"
             "\"swd_hz\":%lu,\"heap\":%lu,"
             "\"uart_port\":%u,\"uart2_port\":%u,\"uart3_port\":%u,\"uart4_port\":%u,"
             "\"dap_port\":%u,\"ssid\":\"%s\",\"ap\":%s}",
             BOARD_CHIP_NAME,
             (int)UART_BRIDGE_CH_COUNT,
             usb_dap_is_mounted() ? "true" : "false",
             (unsigned long)uart_bridge_get_baudrate_ch(0),
             (unsigned long)uart_bridge_get_baudrate_ch(1),
             (unsigned long)b3,
             (unsigned long)b4,
             (unsigned long)swd_get_clock(),
             (unsigned long)esp_get_free_heap_size(),
             (unsigned)UART_TCP_PORT,
             (unsigned)UART2_TCP_PORT,
             (unsigned)UART3_TCP_PORT,
             (unsigned)UART4_TCP_PORT,
             (unsigned)DAP_TCP_PORT,
             esc_ssid,
             wifi_manager_is_ap_active() ? "true" : "false");
    httpd_resp_set_type(req, "application/json");
    return httpd_resp_send(req, buf, HTTPD_RESP_USE_STRLEN);
}

static esp_err_t baud_post_handler(httpd_req_t *req)
{
    char query[96] = {0};
    char val_str[24] = {0};
    char ch_str[8] = {0};
    int ch_idx = 0;
    bool ok = false;

    if (httpd_req_get_url_query_str(req, query, sizeof(query)) == ESP_OK) {
        if (httpd_query_key_value(query, "ch", ch_str, sizeof(ch_str)) == ESP_OK) {
            int c = atoi(ch_str);
            if (c >= 1 && c <= UART_BRIDGE_CH_COUNT) {
                ch_idx = c - 1;
            }
        }
        if (httpd_query_key_value(query, "value", val_str, sizeof(val_str)) == ESP_OK) {
            uint32_t baud = (uint32_t)strtoul(val_str, NULL, 10);
            if (uart_bridge_set_baudrate_ch(ch_idx, baud) == ESP_OK) {
                ok = true;
            }
        }
    }

    char resp[96];
    snprintf(resp, sizeof(resp), "{\"ok\":%s,\"ch\":%d,\"baud\":%lu}",
             ok ? "true" : "false",
             ch_idx + 1,
             (unsigned long)uart_bridge_get_baudrate_ch(ch_idx));
    httpd_resp_set_type(req, "application/json");
    return httpd_resp_send(req, resp, HTTPD_RESP_USE_STRLEN);
}

static esp_err_t reset_post_handler(httpd_req_t *req)
{
    ESP_LOGI(TAG, "网页触发目标板硬件复位 (nRESET)");
    swd_set_nreset(true);
    vTaskDelay(pdMS_TO_TICKS(50));
    swd_set_nreset(false);

    httpd_resp_set_type(req, "application/json");
    return httpd_resp_send(req, "{\"ok\":true}", HTTPD_RESP_USE_STRLEN);
}

static esp_err_t wifi_post_handler(httpd_req_t *req)
{
    char query[256] = {0};
    char raw_ssid[96] = {0};
    char raw_pass[128] = {0};
    char ssid[33] = {0};
    char pass[65] = {0};
    bool ok = false;

    if (httpd_req_get_url_query_str(req, query, sizeof(query)) == ESP_OK &&
        httpd_query_key_value(query, "ssid", raw_ssid, sizeof(raw_ssid)) == ESP_OK) {
        url_decode(raw_ssid, ssid, sizeof(ssid));
        if (httpd_query_key_value(query, "pass", raw_pass, sizeof(raw_pass)) == ESP_OK) {
            url_decode(raw_pass, pass, sizeof(pass));
        }
        if (wifi_manager_save_credentials(ssid, pass) == ESP_OK) {
            ok = true;
        }
    }

    httpd_resp_set_type(req, "application/json");
    esp_err_t res = httpd_resp_send(req, ok ? "{\"ok\":true}" : "{\"ok\":false}", HTTPD_RESP_USE_STRLEN);
    if (ok) {
        xTaskCreate(delayed_restart_task, "wifi_reboot", 2048, NULL, 3, NULL);
    }
    return res;
}

static esp_err_t pins_get_handler(httpd_req_t *req)
{
    const board_pin_cfg_t *p = pin_config_get();
    char buf[256];
    snprintf(buf, sizeof(buf),
             "{\"chip\":\"%s\",\"nrst\":%d,\"clk\":%d,\"dio\":%d,"
             "\"u1tx\":%d,\"u1rx\":%d,\"u2tx\":%d,\"u2rx\":%d,"
             "\"u3tx\":%d,\"u3rx\":%d,\"u4tx\":%d,\"u4rx\":%d}",
             BOARD_CHIP_NAME,
             (int)p->swd_nrst, (int)p->swd_clk, (int)p->swd_dio,
             (int)p->uart1_tx, (int)p->uart1_rx,
             (int)p->uart2_tx, (int)p->uart2_rx,
             (int)p->uart3_tx, (int)p->uart3_rx,
             (int)p->uart4_tx, (int)p->uart4_rx);
    httpd_resp_set_type(req, "application/json");
    return httpd_resp_send(req, buf, HTTPD_RESP_USE_STRLEN);
}

static bool query_get_int(const char *query, const char *key, int *out)
{
    char val[16] = {0};
    if (httpd_query_key_value(query, key, val, sizeof(val)) == ESP_OK) {
        *out = atoi(val);
        return true;
    }
    return false;
}

static esp_err_t pins_post_handler(httpd_req_t *req)
{
    char query[256] = {0};
    board_pin_cfg_t cfg = *pin_config_get();
    bool ok = false;

    if (httpd_req_get_url_query_str(req, query, sizeof(query)) == ESP_OK) {
        int v = 0;
        if (query_get_int(query, "nrst", &v)) cfg.swd_nrst = (gpio_num_t)v;
        if (query_get_int(query, "clk",  &v)) cfg.swd_clk  = (gpio_num_t)v;
        if (query_get_int(query, "dio",  &v)) cfg.swd_dio  = (gpio_num_t)v;
        if (query_get_int(query, "u1tx", &v)) cfg.uart1_tx = (gpio_num_t)v;
        if (query_get_int(query, "u1rx", &v)) cfg.uart1_rx = (gpio_num_t)v;
        if (query_get_int(query, "u2tx", &v)) cfg.uart2_tx = (gpio_num_t)v;
        if (query_get_int(query, "u2rx", &v)) cfg.uart2_rx = (gpio_num_t)v;
        if (query_get_int(query, "u3tx", &v)) cfg.uart3_tx = (gpio_num_t)v;
        if (query_get_int(query, "u3rx", &v)) cfg.uart3_rx = (gpio_num_t)v;
        if (query_get_int(query, "u4tx", &v)) cfg.uart4_tx = (gpio_num_t)v;
        if (query_get_int(query, "u4rx", &v)) cfg.uart4_rx = (gpio_num_t)v;

        if (pin_config_save(&cfg) == ESP_OK) {
            ok = true;
        }
    }

    httpd_resp_set_type(req, "application/json");
    esp_err_t res = httpd_resp_send(req, ok ? "{\"ok\":true}" : "{\"ok\":false}", HTTPD_RESP_USE_STRLEN);
    if (ok) {
        xTaskCreate(delayed_restart_task, "pin_reboot", 2048, NULL, 3, NULL);
    }
    return res;
}

esp_err_t web_console_init(void)
{
    httpd_config_t config = HTTPD_DEFAULT_CONFIG();
    config.task_priority = 4;
    config.max_uri_handlers = 16;
    config.recv_wait_timeout = 15;

    httpd_handle_t server = NULL;
    esp_err_t err = httpd_start(&server, &config);
    if (err != ESP_OK) {
        ESP_LOGE(TAG, "启动 HTTP 网页控制台失败: %s", esp_err_to_name(err));
        return err;
    }

    const httpd_uri_t uri_index    = { .uri = "/",              .method = HTTP_GET,  .handler = index_get_handler };
    const httpd_uri_t uri_wifi_pg  = { .uri = "/wifi",          .method = HTTP_GET,  .handler = wifi_page_get_handler };
    const httpd_uri_t uri_scan     = { .uri = "/api/wifi_scan", .method = HTTP_GET,  .handler = wifi_scan_get_handler };
    const httpd_uri_t uri_status   = { .uri = "/api/status",    .method = HTTP_GET,  .handler = status_get_handler };
    const httpd_uri_t uri_baud     = { .uri = "/api/baud",      .method = HTTP_POST, .handler = baud_post_handler };
    const httpd_uri_t uri_reset    = { .uri = "/api/reset",     .method = HTTP_POST, .handler = reset_post_handler };
    const httpd_uri_t uri_wifi     = { .uri = "/api/wifi",      .method = HTTP_POST, .handler = wifi_post_handler };
    const httpd_uri_t uri_pins_g   = { .uri = "/api/pins",      .method = HTTP_GET,  .handler = pins_get_handler };
    const httpd_uri_t uri_pins_p   = { .uri = "/api/pins",      .method = HTTP_POST, .handler = pins_post_handler };

    httpd_register_uri_handler(server, &uri_index);
    httpd_register_uri_handler(server, &uri_wifi_pg);
    httpd_register_uri_handler(server, &uri_scan);
    httpd_register_uri_handler(server, &uri_status);
    httpd_register_uri_handler(server, &uri_baud);
    httpd_register_uri_handler(server, &uri_reset);
    httpd_register_uri_handler(server, &uri_wifi);
    httpd_register_uri_handler(server, &uri_pins_g);
    httpd_register_uri_handler(server, &uri_pins_p);
    offline_flash_register_httpd(server);

    ESP_LOGI(TAG, "网页控制台与扫描配网服务已就绪! 主页: http://<IP>/ | 配网: http://<IP>/wifi");
    return ESP_OK;
}
