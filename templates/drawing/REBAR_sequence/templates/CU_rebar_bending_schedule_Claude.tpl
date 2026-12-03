template template_1343
{
    name = "CU_rebar_bending_schedule6";
    type = GRAPHICAL;
    width = 129;
    maxheight = 99999;
    columns = (1, 1);
    gap = 1;
    fillpolicy = EVEN;
    filldirection = HORIZONTAL;
    fillstartfrom = TOPLEFT;
    margins = (0, 0, 0, 0);
    gridxspacing = 1;
    gridyspacing = 1;
    version = 4;
    created = "03.05.2004 13:23";
    modified = "18.10.2026 21:55";
    notes = "v6: row content type SINGLE_REBAR so tapered bars show their actual dimension instead of a min..max range; total weight = WEIGHT x NUMBER; size read from parent group";
    colors = "153;152;160;161;162;163;164;165;154;155;156;157;158;159;";

    header _tmp_1
    {
        name = "Header";
        height = 5;

        text _tmp_2
        {
            name = "Tekst";
            x1 = 2;
            y1 = 1;
            x2 = 2;
            y2 = 1;
            string = "REBAR BENDING SCHEDULE";
            fontname = "Arial";
            fontcolor = 153;
            fonttype = 2;
            fontsize = 3;
            fontratio = 1;
            fontslant = 0;
            fontstyle = 0;
            angle = 0;
            justify = LEFT;
            pen = -1;
        };
    };

    pageheader _tmp_3
    {
        name = "PageHeader";
        height = 5;
        outputpolicy = NONE;

        text _tmp_4
        {
            name = "Tekst_1";
            x1 = 2.1;
            y1 = 1;
            x2 = 2.1;
            y2 = 1;
            string = "Number";
            fontname = "Arial";
            fontcolor = 153;
            fonttype = 2;
            fontsize = 2;
            fontratio = 1;
            fontslant = 0;
            fontstyle = 0;
            angle = 0;
            justify = CENTERED;
            pen = -1;
        };

        rectangle _tmp_5
        {
            name = "Rechthoek";
            x1 = 0;
            y1 = 5;
            x2 = 129;
            y2 = 0;
            filled = FALSE;
            filltype = -1;
            pen = -1;
            color = 153;
            linetype = 1;
            linewidth = 1;
        };

        lineorarc _tmp_6
        {
            name = "Lijn of boog_2";
            x1 = 42;
            y1 = 0;
            x2 = 42;
            y2 = 5;
            pen = -1;
            color = 153;
            linetype = 1;
            linewidth = 1;
            bulge = 0;
        };

        text _tmp_7
        {
            name = "Tekst_5";
            x1 = 48.8;
            y1 = 1;
            x2 = 48.8;
            y2 = 1;
            string = "Length";
            fontname = "Arial";
            fontcolor = 153;
            fonttype = 2;
            fontsize = 2;
            fontratio = 1;
            fontslant = 0;
            fontstyle = 0;
            angle = 0;
            justify = CENTERED;
            pen = -1;
        };

        lineorarc _tmp_8
        {
            name = "Lijn of boog_4";
            x1 = 64;
            y1 = 0;
            x2 = 64;
            y2 = 5;
            pen = -1;
            color = 153;
            linetype = 1;
            linewidth = 1;
            bulge = 0;
        };

        text _tmp_9
        {
            name = "Tekst_6";
            x1 = 66.8;
            y1 = 1;
            x2 = 66.8;
            y2 = 1;
            string = "Kg/per";
            fontname = "Arial";
            fontcolor = 153;
            fonttype = 2;
            fontsize = 2;
            fontratio = 1;
            fontslant = 0;
            fontstyle = 0;
            angle = 0;
            justify = CENTERED;
            pen = -1;
        };

        text _tmp_10
        {
            name = "Tekst_8";
            x1 = 101.8;
            y1 = 1;
            x2 = 101.8;
            y2 = 1;
            string = "Bending shape";
            fontname = "Arial";
            fontcolor = 153;
            fonttype = 2;
            fontsize = 2;
            fontratio = 1;
            fontslant = 0;
            fontstyle = 0;
            angle = 0;
            justify = CENTERED;
            pen = -1;
        };

        text _tmp_11
        {
            name = "Tekst_2";
            x1 = 15.9;
            y1 = 1;
            x2 = 15.9;
            y2 = 1;
            string = "Diameter";
            fontname = "Arial";
            fontcolor = 153;
            fonttype = 2;
            fontsize = 2;
            fontratio = 1;
            fontslant = 0;
            fontstyle = 0;
            angle = 0;
            justify = CENTERED;
            pen = -1;
        };

        lineorarc _tmp_12
        {
            name = "Lijn of boog";
            x1 = 14;
            y1 = 0;
            x2 = 14;
            y2 = 5;
            pen = -1;
            color = 153;
            linetype = 1;
            linewidth = 1;
            bulge = 0;
        };

        lineorarc _tmp_13
        {
            name = "Lijn of boog_1";
            x1 = 29;
            y1 = 0;
            x2 = 29;
            y2 = 5;
            pen = -1;
            color = 153;
            linetype = 1;
            linewidth = 1;
            bulge = 0;
        };

        text _tmp_14
        {
            name = "Tekst_3";
            x1 = 30.5;
            y1 = 1;
            x2 = 30.5;
            y2 = 1;
            string = "Quantity";
            fontname = "Arial";
            fontcolor = 153;
            fonttype = 2;
            fontsize = 2;
            fontratio = 1;
            fontslant = 0;
            fontstyle = 0;
            angle = 0;
            justify = CENTERED;
            pen = -1;
        };

        lineorarc _tmp_15
        {
            name = "Lijn of boog_5";
            x1 = 78;
            y1 = 0;
            x2 = 78;
            y2 = 5;
            pen = -1;
            color = 153;
            linetype = 1;
            linewidth = 1;
            bulge = 0;
        };

        text _tmp_16
        {
            name = "Tekst_7";
            x1 = 81.1;
            y1 = 1;
            x2 = 81.1;
            y2 = 1;
            string = "Weight";
            fontname = "Arial";
            fontcolor = 153;
            fonttype = 2;
            fontsize = 2;
            fontratio = 1;
            fontslant = 0;
            fontstyle = 0;
            angle = 0;
            justify = CENTERED;
            pen = -1;
        };

        lineorarc _tmp_17
        {
            name = "Lijn of boog_6";
            x1 = 93;
            y1 = 0;
            x2 = 93;
            y2 = 5;
            pen = -1;
            color = 153;
            linetype = 1;
            linewidth = 1;
            bulge = 0;
        };
    };

    row row_unified
    {
        name = "UnifiedRebar";
        height = 16;
        visibility = TRUE;
        usecolumns = FALSE;
        rule = "if (GetValue(\"CLASS\") != 100) then\n  Output()\nelse\n  StepOver()\nendif\n";
        contenttype = "SINGLE_REBAR";
        sorttype = COMBINE;

        valuefield _tmp_18
        {
            name = "Pos";
            location = (1, 6);
            formula = "GetValue(\"REBAR_POS\")";
            maxnumoflines = 1;
            datatype = STRING;
            class = "";
            cacheable = TRUE;
            formatzeroasempty = FALSE;
            justify = CENTERED;
            visibility = TRUE;
            angle = 0;
            length = 8;
            decimals = 0;
            sortdirection = ASCENDING;
            fontname = "Arial";
            fontcolor = 153;
            fonttype = 2;
            fontsize = 2.5;
            fontratio = 1;
            fontstyle = 0;
            fontslant = 0;
            pen = 6;
            oncombine = NONE;
            aligncontenttotop = FALSE;
        };

        valuefield _tmp_20
        {
            name = "SIZE";
            location = (19, 6);
            formula = "GetValue(\"REBAR.SIZE\")";
            maxnumoflines = 1;
            datatype = STRING;
            class = "";
            cacheable = TRUE;
            formatzeroasempty = FALSE;
            justify = LEFT;
            visibility = TRUE;
            angle = 0;
            length = 4;
            decimals = 0;
            sortdirection = DESCENDING;
            fontname = "Arial";
            fontcolor = 153;
            fonttype = 2;
            fontsize = 2.5;
            fontratio = 1;
            fontstyle = 0;
            fontslant = 0;
            pen = 6;
            oncombine = NONE;
            aligncontenttotop = FALSE;
        };

        valuefield _tmp_24
        {
            name = "NUMBER";
            location = (31, 6);
            formula = "GetValue(\"NUMBER\")";
            maxnumoflines = 1;
            datatype = INTEGER;
            class = "";
            cacheable = TRUE;
            formatzeroasempty = FALSE;
            justify = CENTERED;
            visibility = TRUE;
            angle = 0;
            length = 5;
            decimals = 0;
            sortdirection = NONE;
            fontname = "Arial";
            fontcolor = 153;
            fonttype = 2;
            fontsize = 2.5;
            fontratio = 1;
            fontstyle = 0;
            fontslant = 0;
            pen = 6;
            oncombine = SUM;
            aligncontenttotop = FALSE;
        };

        valuefield _tmp_21
        {
            name = "LENGTH";
            location = (47.163818359375, 6);
            formula = "GetValue(\"LENGTH\")";
            maxnumoflines = 1;
            datatype = DOUBLE;
            class = "Length";
            cacheable = TRUE;
            formatzeroasempty = FALSE;
            justify = CENTERED;
            visibility = TRUE;
            angle = 0;
            length = 7;
            decimals = 0;
            sortdirection = DESCENDING;
            fontname = "Arial";
            fontcolor = 153;
            fonttype = 2;
            fontsize = 2.5;
            fontratio = 1;
            fontstyle = 0;
            fontslant = 0;
            pen = 6;
            oncombine = NONE;
            unit = "mm";
            aligncontenttotop = FALSE;
        };

        valuefield _tmp_22
        {
            name = "WEIGHT";
            location = (66, 6);
            formula = "GetValue(\"WEIGHT\")";
            maxnumoflines = 1;
            datatype = DOUBLE;
            class = "Weight";
            cacheable = TRUE;
            formatzeroasempty = FALSE;
            justify = CENTERED;
            visibility = TRUE;
            angle = 0;
            length = 6;
            decimals = 2;
            sortdirection = NONE;
            fontname = "Arial";
            fontcolor = 153;
            fonttype = 2;
            fontsize = 2.5;
            fontratio = 1;
            fontstyle = 0;
            fontslant = 0;
            pen = 6;
            oncombine = NONE;
            unit = "kg";
            aligncontenttotop = FALSE;
        };

        valuefield _tmp_23
        {
            name = "TOTWGHT";
            location = (80, 6);
            formula = "GetValue(\"WEIGHT\") * GetValue(\"NUMBER\")";
            maxnumoflines = 1;
            datatype = DOUBLE;
            class = "Weight";
            cacheable = TRUE;
            formatzeroasempty = FALSE;
            justify = CENTERED;
            visibility = TRUE;
            angle = 0;
            length = 7;
            decimals = 1;
            sortdirection = NONE;
            fontname = "Arial";
            fontcolor = 153;
            fonttype = 2;
            fontsize = 2.5;
            fontratio = 1;
            fontstyle = 0;
            fontslant = 0;
            pen = 6;
            oncombine = SUM;
            unit = "kg";
            aligncontenttotop = FALSE;
        };

        graphicalfield _tmp_25
        {
            name = "field_REBAR_SHAPE";
            location = (95, 1);
            field = "CONTENTTYPE";
            height = 14;
            width = 32;

            userattribute _tmp_26
            {
                name = "FontName";
                value = "Arial Narrow";
            };

            userattribute _tmp_27
            {
                name = "FontColor";
                value = "1";
            };

            userattribute _tmp_28
            {
                name = "FontSize";
                value = "2.0";
            };
        };

        lineorarc _tmp_19
        {
            name = "LineOrArc_0";
            x1 = 0;
            y1 = 0;
            x2 = 129;
            y2 = 0;
            pen = -1;
            color = 153;
            linetype = 1;
            linewidth = 1;
            bulge = 0;
        };

        lineorarc _tmp_31
        {
            name = "Lijn of boog_26";
            x1 = 0;
            y1 = 16;
            x2 = 0;
            y2 = 0;
            pen = -1;
            color = 153;
            linetype = 1;
            linewidth = 1;
            bulge = 0;
        };

        lineorarc _tmp_29
        {
            name = "Lijn of boog_25";
            x1 = 14;
            y1 = 16;
            x2 = 14;
            y2 = 0;
            pen = -1;
            color = 153;
            linetype = 1;
            linewidth = 1;
            bulge = 0;
        };

        lineorarc _tmp_30
        {
            name = "Lijn of boog_7";
            x1 = 29;
            y1 = 16;
            x2 = 29;
            y2 = 0;
            pen = -1;
            color = 153;
            linetype = 1;
            linewidth = 1;
            bulge = 0;
        };

        lineorarc _tmp_32
        {
            name = "Lijn of boog_27";
            x1 = 42;
            y1 = 16;
            x2 = 42;
            y2 = 0;
            pen = -1;
            color = 153;
            linetype = 1;
            linewidth = 1;
            bulge = 0;
        };

        lineorarc _tmp_33
        {
            name = "Lijn of boog_29";
            x1 = 64;
            y1 = 16;
            x2 = 64;
            y2 = 0;
            pen = -1;
            color = 153;
            linetype = 1;
            linewidth = 1;
            bulge = 0;
        };

        lineorarc _tmp_34
        {
            name = "Lijn of boog_30";
            x1 = 78;
            y1 = 16;
            x2 = 78;
            y2 = 0;
            pen = -1;
            color = 153;
            linetype = 1;
            linewidth = 1;
            bulge = 0;
        };

        lineorarc _tmp_35
        {
            name = "Lijn of boog_31";
            x1 = 93;
            y1 = 16;
            x2 = 93;
            y2 = 0;
            pen = -1;
            color = 153;
            linetype = 1;
            linewidth = 1;
            bulge = 0;
        };

        lineorarc _tmp_36
        {
            name = "Lijn of boog_32";
            x1 = 129;
            y1 = 16;
            x2 = 129;
            y2 = 0;
            pen = -1;
            color = 153;
            linetype = 1;
            linewidth = 1;
            bulge = 0;
        };
    };

    footer _tmp_87
    {
        name = "Footer";
        height = 5;

        valuefield _tmp_88
        {
            name = "TOTAL";
            location = (80, 1);
            formula = "Sum(\"TOTWGHT\")";
            maxnumoflines = 1;
            datatype = DOUBLE;
            class = "Weight";
            cacheable = TRUE;
            formatzeroasempty = FALSE;
            justify = CENTERED;
            visibility = TRUE;
            angle = 0;
            length = 7;
            decimals = 1;
            sortdirection = NONE;
            fontname = "Arial";
            fontcolor = 153;
            fonttype = 2;
            fontsize = 2.5;
            fontratio = 1;
            fontstyle = 0;
            fontslant = 0;
            pen = 6;
            oncombine = NONE;
            unit = "kg";
            aligncontenttotop = FALSE;
        };

        text _tmp_89
        {
            name = "Text_Total";
            x1 = 71;
            y1 = 1;
            x2 = 71;
            y2 = 1;
            string = "Total:";
            fontname = "Arial";
            fontcolor = 153;
            fonttype = 2;
            fontsize = 2;
            fontratio = 1;
            fontslant = 0;
            fontstyle = 0;
            angle = 0;
            justify = CENTERED;
            pen = -1;
        };

        lineorarc _tmp_90
        {
            name = "Line_Total_L";
            x1 = 64;
            y1 = 0;
            x2 = 64;
            y2 = 5;
            pen = -1;
            color = 153;
            linetype = 1;
            linewidth = 1;
            bulge = 0;
        };

        lineorarc _tmp_91
        {
            name = "Line_Total_M";
            x1 = 78;
            y1 = 0;
            x2 = 78;
            y2 = 5;
            pen = -1;
            color = 153;
            linetype = 1;
            linewidth = 1;
            bulge = 0;
        };

        lineorarc _tmp_92
        {
            name = "Line_Total_R";
            x1 = 93;
            y1 = 0;
            x2 = 93;
            y2 = 5;
            pen = -1;
            color = 153;
            linetype = 1;
            linewidth = 1;
            bulge = 0;
        };

        lineorarc _tmp_93
        {
            name = "Line_Total_B";
            x1 = 64;
            y1 = 0;
            x2 = 93;
            y2 = 0;
            pen = -1;
            color = 153;
            linetype = 1;
            linewidth = 1;
            bulge = 0;
        };
    };
};