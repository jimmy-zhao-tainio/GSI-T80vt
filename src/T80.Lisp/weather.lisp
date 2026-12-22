(wx:weather
  (wx:layers :wind :temperature :pressure :radar)

  (wx:forecast-panel
    (wx:trace :temperature :fill t)
    (wx:overlay (wx:bars :precipitation :total 24)
                (wx:field :cloud))
    (wx:trace :wind-speed :arrows :wind-direction :fill t)
    (wx:trace :pressure :fill t))

  (wx:keys
    "L"      :local          "R"        :globe       "0" :globe
    "Left"   :previous-hour  "Right"    :next-hour
    "PageUp" :previous-day   "PageDown" :next-day
    "Home"   :now            "End"      :end
    "Space"  :pause          "F5"       :refresh
    "+"      :zoom-in        "-"        :zoom-out))
