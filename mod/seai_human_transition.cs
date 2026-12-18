// Invalidate old scheduled callbacks before a new Human mission loads.
// No simulation-object queries or orders during the engine's loading phase.
$SEAI::active = false;
$SEAI::generation++;
$SEAIHA3::active = false;
$SEAIHA3::generation++;
$SEAIEngage::active = false;
$SEAIEngage::pending = 0;
$SEAIEngage::epoch++;
if ($SEAIEngageUI::active)
{
   removeGeneralOrder($SEAIEngageUI::yesLabel);
   removeGeneralOrder($SEAIEngageUI::noLabel);
}
$SEAIEngageUI::active = false;
$SEAIEngageUI::token = 0;
$SEAI4::active = false;
$SEAI4::generation++;
$SEAIHA4::active = false;
$SEAIHA4::generation++;
$SEAI4Engage::active = false;
$SEAI4Engage::pending = 0;
$SEAI4Engage::epoch++;
if ($SEAI4EngageUI::active)
{
   removeGeneralOrder($SEAI4EngageUI::yesLabel);
   removeGeneralOrder($SEAI4EngageUI::noLabel);
}
$SEAI4EngageUI::active = false;
$SEAI4EngageUI::token = 0;
$SEAI4Boot::pending = false;
$SEAI4Boot::generation++;
$SEAIHuman::active = false;
$SEAIHuman::generation++;
$SEAIHC::active = false;
$SEAIHC::generation++;
$SEAIHumanEngage::active = false;
$SEAIHumanEngage::pending = 0;
$SEAIHumanEngage::epoch++;
if ($SEAIHumanEngageUI::active)
{
   removeGeneralOrder($SEAIHumanEngageUI::yesLabel);
   removeGeneralOrder($SEAIHumanEngageUI::noLabel);
}
$SEAIHumanEngageUI::active = false;
$SEAIHumanEngageUI::token = 0;
$SEAIHumanBoot::pending = false;
$SEAIHumanBoot::generation++;
